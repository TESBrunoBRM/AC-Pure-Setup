use crate::Result;
use crate::config::{self, Diagnosis, Ini, Profile, SETTINGS, VIDEO, WEATHER, valid_hash};
use crate::files::{
    check_path, hash, hash_at, hash_bytes, invalid, metadata, relative, small, under,
};
use crate::steam::{Installation, require_closed};
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet};
use std::fs::{self, File, OpenOptions};
use std::io::{Read, Write};
use std::os::windows::ffi::OsStrExt;
use std::path::{Path, PathBuf};
use tempfile::{NamedTempFile, TempDir};
use windows_sys::Win32::Storage::FileSystem::{
    MOVEFILE_REPLACE_EXISTING, MOVEFILE_WRITE_THROUGH, MoveFileExW,
};

#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord, Deserialize, Serialize)]
pub enum Scope {
    Game,
    Config,
}

#[derive(Clone, Debug, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub struct Change {
    pub scope: Scope,
    pub file: String,
    pub before: Option<String>,
    pub after: String,
}

#[derive(Clone, Copy, PartialEq)]
pub(crate) enum Guard {
    None,
    FreeCsp,
    NewPure,
    ExistingPreview,
}

pub struct Plan {
    pub ac: Installation,
    pub title: String,
    pub notes: Vec<String>,
    pub changes: Vec<Change>,
    pub(crate) guard: Guard,
    stage: TempDir,
}

impl Plan {
    pub(crate) fn new(ac: Installation, title: &str, guard: Guard) -> Result<Self> {
        Ok(Self {
            ac,
            title: title.to_owned(),
            notes: vec![],
            changes: vec![],
            guard,
            stage: tempfile::Builder::new()
                .prefix("ac-pure-rust-stage-")
                .tempdir()?,
        })
    }

    pub(crate) fn stage_new(
        &mut self,
        scope: Scope,
        name: &str,
        input: impl Read,
        length: u64,
    ) -> Result<()> {
        let destination = target(&self.ac, scope, name)?;
        let before = hash_at(&destination, false)?;
        let staged = under(self.stage.path(), &slot(self.changes.len()))?;
        let mut file = OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(&staged)?;
        let copied = std::io::copy(&mut input.take(length + 1), &mut file)?;
        if copied != length {
            return Err(
                invalid("Un archivo descomprimido tiene un tamaño distinto al previsto.").into(),
            );
        }
        file.sync_all()?;
        drop(file);
        let after = hash(File::open(&staged)?)?;
        if before.as_ref() == Some(&after) {
            fs::remove_file(staged)?;
            return Ok(());
        }
        if before.is_some() {
            return Err(invalid(
                "Un archivo del mod ya existe con otro contenido. Se conserva la instalación.",
            )
            .into());
        }
        self.changes.push(Change {
            scope,
            file: name.to_owned(),
            before,
            after,
        });
        Ok(())
    }

    pub(crate) fn setting(
        &mut self,
        name: &str,
        before: Option<&[u8]>,
        bytes: Vec<u8>,
    ) -> Result<()> {
        if before == Some(bytes.as_slice()) || before.is_none() && bytes.is_empty() {
            return Ok(());
        }
        let _ = target(&self.ac, Scope::Config, name)?;
        let staged = under(self.stage.path(), &slot(self.changes.len()))?;
        write_new(&staged, &bytes)?;
        self.changes.push(Change {
            scope: Scope::Config,
            file: name.to_owned(),
            before: before.map(hash_bytes),
            after: hash_bytes(&bytes),
        });
        Ok(())
    }
}

fn read_config(ac: &Installation, path: &str) -> Result<Option<Vec<u8>>> {
    let file = under(&ac.config, path)?;
    if metadata(&file)?.is_none() {
        return Ok(None);
    }
    Ok(Some(small(&file, 1024 * 1024)?))
}

pub fn compare(ac: Installation, profile: &Profile) -> Result<Plan> {
    let current = config::inspect(&ac)?;
    let mut plan = Plan::new(ac, "Comparar perfil", Guard::None)?;
    profile_settings(&mut plan, profile, &current, false)?;
    Ok(plan)
}

pub(crate) fn profile_settings(
    plan: &mut Plan,
    profile: &Profile,
    current: &Diagnosis,
    prepared_pure: bool,
) -> Result<()> {
    let csp = |value: Option<&str>| value.unwrap_or("sin confirmar").to_owned();
    plan.notes.push(format!(
        "CSP · perfil {} / equipo {}",
        csp(profile.csp.as_deref()),
        csp(current.profile.csp.as_deref())
    ));
    plan.notes.push(format!(
        "Pure Gamma · perfil {} / equipo {}",
        csp(profile.gamma.as_deref()),
        csp(current.profile.gamma.as_deref())
    ));
    if profile.csp.is_some() && profile.csp != current.profile.csp {
        plan.notes.push(
            "Para reproducir el clima exacto se necesita la versión de CSP del perfil.".into(),
        );
    }
    if !prepared_pure && profile.gamma.is_some() && current.profile.gamma.is_none() {
        plan.notes.push(
            "Falta Pure del perfil. Puedes usar tu ZIP oficial con el CSP Preview de referencia."
                .into(),
        );
    }
    if check_path(&plan.ac.config).is_err() {
        plan.notes.push("La carpeta de configuración está redirigida o usa un enlace. Revisa los ajustes en Content Manager.".into());
        return Ok(());
    }
    let exact = current.exact_preview
        && profile.csp.as_deref() == Some("0.3.0-preview675")
        && profile.csp_build == Some(4210);
    let can_weather = exact
        && current.weather_files
        && match profile.style.as_deref() {
            Some("Gamma") => {
                profile.gamma.as_deref() == Some("3.21")
                    && (prepared_pure || current.profile.gamma == profile.gamma)
            }
            Some("LCS") => {
                profile.lcs.as_deref() == Some("3.21") && current.profile.lcs == profile.lcs
            }
            _ => false,
        };
    let mut groups: BTreeMap<&str, Vec<_>> = BTreeMap::new();
    for item in SETTINGS {
        groups.entry(item.file).or_default().push(item);
    }
    for (file, settings) in groups {
        let before = read_config(&plan.ac, file)?;
        let mut ini = Ini::parse(before.as_deref().unwrap_or_default())?;
        let stock = if exact && file != VIDEO {
            config::stock_setting(&plan.ac, file)?
        } else {
            None
        };
        for item in settings {
            let Some(value) = profile.visual.get(item.label) else {
                continue;
            };
            if current.profile.visual.get(item.label) == Some(value) {
                continue;
            }
            let allowed = !item.compare_only
                && (file == VIDEO && before.is_some()
                    || stock
                        .as_ref()
                        .and_then(|ini| ini.get(item.section, item.key))
                        .and_then(|s| s.parse().ok())
                        .is_some_and(|n| item.accepts(n)));
            let applied =
                allowed && ini.write(item.section, item.key, &value.to_string(), file != VIDEO);
            if applied && file != VIDEO && plan.guard == Guard::None {
                plan.guard = Guard::ExistingPreview;
            }
            plan.notes.push(format!(
                "{} → {} · {}",
                item.label,
                value,
                if applied {
                    "incluido"
                } else {
                    "revisar en Content Manager"
                }
            ));
        }
        if file == VIDEO
            && let Some(name) = &profile.filter
        {
            if current.profile.filter_sha256 == profile.filter_sha256
                && current.profile.filter.as_ref() == Some(name)
            {
                plan.notes
                    .push(format!("{name} · coincide el INI del filtro seleccionado."));
            } else {
                let filter = if can_weather
                    && profile.style.as_deref() == Some("Gamma")
                    && name == "Realism Ultra"
                {
                    reference_filter(&plan.ac, profile, prepared_pure)?
                } else {
                    false
                };
                if filter && ini.write("POST_PROCESS", "FILTER", name, false) {
                    if plan.guard == Guard::None {
                        plan.guard = Guard::ExistingPreview;
                    }
                    plan.notes.push(
                        "Realism Ultra · filtro y script de referencia coinciden · incluido."
                            .into(),
                    );
                } else {
                    plan.notes.push(format!(
                        "{name} · revisa el filtro y los scripts de referencia en Content Manager."
                    ));
                }
            }
        }
        plan.setting(file, before.as_deref(), ini.bytes())?;
    }
    if can_weather {
        let before = read_config(&plan.ac, WEATHER)?;
        let mut ini = Ini::parse(before.as_deref().unwrap_or_default())?;
        let mut write_weather = |key, value, label| {
            if ini.write("BASIC", key, value, true) {
                plan.notes.push(format!("{label} · incluido"));
            } else {
                plan.notes
                    .push(format!("{label} · revisa Weather FX en Content Manager"));
            }
        };
        if prepared_pure || profile.style != current.profile.style {
            write_weather(
                "IMPLEMENTATION",
                if profile.style.as_deref() == Some("Gamma") {
                    "pure"
                } else {
                    "Pure LCS"
                },
                "Estilo de Weather FX",
            );
        }
        if let Some(active) = profile.weather_fx
            && current.profile.weather_fx != Some(active)
        {
            write_weather(
                "ENABLED",
                if active { "1" } else { "0" },
                "Activación de Weather FX",
            );
        }
        if profile.controller != current.profile.controller {
            let id = match profile.controller.as_deref() {
                Some("Pure") => Some("pureCtrl"),
                Some("Pure Static") => Some("pureCtrl static"),
                _ => None,
            };
            if let Some(id) = id
                && (prepared_pure
                    || config::has_controller(
                        &plan.ac,
                        id,
                        profile.controller.as_deref().unwrap(),
                    )?)
            {
                let quoted = if id == "pureCtrl static" {
                    "'pureCtrl static'"
                } else {
                    "'pureCtrl'"
                };
                write_weather("CONTROLLER", quoted, "Controlador de clima");
            }
        }
        let count = plan.changes.len();
        plan.setting(WEATHER, before.as_deref(), ini.bytes())?;
        if plan.changes.len() > count && plan.guard == Guard::None {
            plan.guard = Guard::ExistingPreview;
        }
    } else if profile
        .style
        .as_deref()
        .is_some_and(|style| matches!(style, "Gamma" | "LCS"))
        && (profile.style != current.profile.style
            || profile.weather_fx != current.profile.weather_fx)
    {
        plan.notes.push("En Content Manager: Settings → Custom Shaders Patch → Weather FX → Active / Weather Style.".into());
    }
    Ok(())
}

fn reference_filter(ac: &Installation, profile: &Profile, prepared_pure: bool) -> Result<bool> {
    let filter = "959E61C1E135559B5F3084EA7127E300063C1296AA92D933F9141591507ED4FB";
    let verified = |path, expected| -> Result<bool> {
        Ok(hash_at(&under(&ac.game, path)?, false)?.as_deref() == Some(expected))
    };
    Ok(profile.filter_sha256.as_deref() == Some(filter)
        && verified("system/cfg/ppfilters/Realism Ultra.ini", filter)?
        && verified(
            "system/cfg/ppfilters/purelcs_scripts/Realism Ultra.lua",
            "9E93CD903EEC84AA218234CA218A1D891901C8FDD7437F4399306BB461836A92",
        )?
        && (prepared_pure
            || verified(
                "system/cfg/ppfilters/purelcs_scripts/pure.lua",
                "1BCB02BAE5C15071A1FE54E153C7CA62CD06FD4E503FABF312EC434D7E6DB435",
            )?))
}

#[derive(Debug, Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
struct Journal {
    identity: String,
    title: String,
    files: Vec<Change>,
}

#[derive(Clone, Debug)]
pub struct RestorePoint {
    id: String,
    pub title: String,
    pub count: usize,
}

pub struct Transactions {
    storage: PathBuf,
}

impl Transactions {
    pub fn windows() -> Result<Self> {
        let local =
            dirs::data_local_dir().ok_or_else(|| invalid("Windows no devolvió LocalAppData."))?;
        Ok(Self::new(
            local.join("AC Pure Setup Rust").join("Respaldos"),
        ))
    }
    pub fn new(storage: PathBuf) -> Self {
        Self { storage }
    }

    pub fn apply(&self, plan: Plan) -> Result<Option<RestorePoint>> {
        self.apply_with(plan, require_closed, |_| Ok(()))
    }

    pub fn apply_with(
        &self,
        plan: Plan,
        closed: impl Fn() -> Result<()>,
        before_copy: impl Fn(usize) -> Result<()>,
    ) -> Result<Option<RestorePoint>> {
        if plan.changes.is_empty() {
            return Ok(None);
        }
        closed()?;
        plan.ac.validate()?;
        let _lock = self.lock()?;
        self.validate_guard(&plan)?;
        let pending = tempfile::Builder::new()
            .prefix("tx-")
            .tempdir_in(&self.storage)?;
        let place = pending.path();
        let journal = Journal {
            identity: identity(&plan.ac),
            title: plan.title.clone(),
            files: plan.changes.clone(),
        };
        for (index, file) in plan.changes.iter().enumerate() {
            let destination = target(&plan.ac, file.scope, &file.file)?;
            if hash_at(&destination, true)? != file.before
                || hash_at(&under(plan.stage.path(), &slot(index))?, false)?.as_ref()
                    != Some(&file.after)
            {
                return Err(
                    invalid("Un archivo cambió desde la vista previa. Prepara otro plan.").into(),
                );
            }
            if let Some(before) = &file.before {
                let backup = under(place, &format!("before/{}", slot(index)))?;
                copy_new(&destination, &backup)?;
                if hash_at(&backup, false)?.as_ref() != Some(before) {
                    return Err(invalid("El archivo original cambió durante el respaldo.").into());
                }
            }
        }
        closed()?;
        plan.ac.validate()?;
        self.validate_guard(&plan)?;
        write_new(
            &under(place, "manifest.json")?,
            &serde_json::to_vec(&journal)?,
        )?;
        let place = pending.keep();
        let result = (|| -> Result<()> {
            for (index, file) in plan.changes.iter().enumerate() {
                before_copy(index)?;
                let destination = target(&plan.ac, file.scope, &file.file)?;
                if hash_at(&destination, true)? != file.before {
                    return Err(invalid("Un destino cambió durante la instalación.").into());
                }
                write_new(&under(&place, &format!("started/{}", slot(index)))?, &[])?;
                replace(
                    &under(plan.stage.path(), &slot(index))?,
                    &destination,
                    &file.after,
                    file.before.as_deref(),
                )?;
            }
            Ok(())
        })();
        if let Err(error) = result {
            let undone = closed().and_then(|_| restore_internal(&plan.ac, &place, &journal));
            let message = if undone.is_ok_and(|(_, conflicts)| conflicts.is_empty()) {
                "Se revirtieron los archivos tocados."
            } else {
                "Abre Restaurar para revisar los archivos pendientes."
            };
            return Err(invalid(format!("{message} {error}")).into());
        }
        Ok(Some(RestorePoint {
            id: place.file_name().unwrap().to_string_lossy().into(),
            title: plan.title,
            count: plan.changes.len(),
        }))
    }

    fn validate_guard(&self, plan: &Plan) -> Result<()> {
        if plan.guard == Guard::None {
            return Ok(());
        }
        let current = config::inspect(&plan.ac)?;
        let valid = match plan.guard {
            Guard::None => true,
            Guard::FreeCsp => {
                !current.csp_clues
                    && !current.sol_files
                    && !current.gamma_files
                    && !current.lcs_files
            }
            Guard::NewPure => current.allows_pure(),
            Guard::ExistingPreview => current.exact_preview,
        };
        if !valid {
            return Err(invalid(
                "La instalación dejó de cumplir los requisitos de la vista previa.",
            )
            .into());
        }
        Ok(())
    }

    pub fn available(&self, ac: &Installation) -> Result<Vec<RestorePoint>> {
        check_path(&self.storage)?;
        if !self.storage.is_dir() {
            return Ok(vec![]);
        }
        let mut result = Vec::new();
        for entry in fs::read_dir(&self.storage)? {
            let entry = entry?;
            let id = entry.file_name().to_string_lossy().into_owned();
            if !id.starts_with("tx-") {
                continue;
            }
            if let Ok((_, journal)) = self.open(ac, &id) {
                let date = entry.metadata().and_then(|x| x.modified()).ok();
                result.push((
                    date,
                    RestorePoint {
                        id,
                        title: journal.title,
                        count: journal.files.len(),
                    },
                ));
            }
        }
        result.sort_by_key(|(date, _)| std::cmp::Reverse(*date));
        Ok(result.into_iter().map(|(_, point)| point).collect())
    }

    pub fn preview(
        &self,
        ac: &Installation,
        point: &RestorePoint,
    ) -> Result<Vec<(String, String)>> {
        let (dir, journal) = self.open(ac, &point.id)?;
        let mut result = Vec::new();
        for (index, file) in journal.files.iter().enumerate() {
            if !is_started(&dir, index)? {
                continue;
            }
            let current = target(ac, file.scope, &file.file).and_then(|path| hash_at(&path, false));
            if current.as_ref().is_ok_and(|value| *value == file.before) {
                continue;
            }
            let action = if current.is_ok_and(|value| value.as_ref() == Some(&file.after)) {
                if file.before.is_some() {
                    "Restaurar"
                } else {
                    "Retirar"
                }
            } else {
                "Conservar · cambió o no está accesible"
            };
            result.push((file.file.clone(), action.to_owned()));
        }
        Ok(result)
    }

    pub fn restore(&self, ac: &Installation, point: &RestorePoint) -> Result<(usize, Vec<String>)> {
        require_closed()?;
        self.restore_checked(ac, point)
    }

    pub fn restore_checked(
        &self,
        ac: &Installation,
        point: &RestorePoint,
    ) -> Result<(usize, Vec<String>)> {
        ac.validate()?;
        let _lock = self.lock()?;
        let (place, journal) = self.open(ac, &point.id)?;
        restore_internal(ac, &place, &journal)
    }

    fn open(&self, ac: &Installation, id: &str) -> Result<(PathBuf, Journal)> {
        if !id.starts_with("tx-") || !id.bytes().all(|c| c.is_ascii_alphanumeric() || c == b'-') {
            return Err(invalid("Identificador de respaldo incorrecto.").into());
        }
        let path = under(&self.storage, id)?;
        if under(&path, "restored")?.exists() {
            return Err(invalid("El respaldo ya fue restaurado.").into());
        }
        let journal: Journal =
            serde_json::from_slice(&small(&under(&path, "manifest.json")?, 8 * 1024 * 1024)?)?;
        let mut unique = BTreeSet::new();
        if journal.identity != identity(ac)
            || journal.files.is_empty()
            || journal.files.len() > 20_000
            || journal.files.iter().any(|file| {
                !valid_hash(&file.after)
                    || file.before.as_deref().is_some_and(|hash| !valid_hash(hash))
                    || relative(&file.file).is_err()
                    || !allowed(file.scope, &file.file)
                    || !unique.insert((file.scope, file.file.to_lowercase()))
            })
        {
            return Err(invalid("El manifiesto del respaldo no es válido.").into());
        }
        Ok((path, journal))
    }

    fn lock(&self) -> Result<File> {
        check_path(&self.storage)?;
        fs::create_dir_all(&self.storage)?;
        let file = OpenOptions::new()
            .create(true)
            .truncate(false)
            .read(true)
            .write(true)
            .open(under(&self.storage, "operation.lock")?)?;
        file.try_lock()
            .map_err(|_| invalid("Hay otra instalación o restauración en curso."))?;
        Ok(file)
    }
}

fn restore_internal(
    ac: &Installation,
    path: &Path,
    journal: &Journal,
) -> Result<(usize, Vec<String>)> {
    let mut restored = 0;
    let mut conflicts = Vec::new();
    for (index, file) in journal.files.iter().enumerate().rev() {
        if !is_started(path, index)? {
            continue;
        }
        let outcome = (|| -> Result<bool> {
            let destination = target(ac, file.scope, &file.file)?;
            let actual = hash_at(&destination, true)?;
            if actual == file.before {
                return Ok(false);
            }
            if actual.as_ref() != Some(&file.after) {
                return Err(invalid("El archivo cambió después de instalar.").into());
            }
            if let Some(before) = &file.before {
                let backup = under(path, &format!("before/{}", slot(index)))?;
                replace(&backup, &destination, before, Some(&file.after))?;
            } else {
                check_path(&destination)?;
                fs::remove_file(&destination)?;
            }
            Ok(true)
        })();
        match outcome {
            Ok(true) => restored += 1,
            Ok(false) => {}
            Err(_) => conflicts.push(file.file.clone()),
        }
    }
    if conflicts.is_empty() {
        write_new(&under(path, "restored")?, &[])?;
    }
    Ok((restored, conflicts))
}

fn replace(source: &Path, target: &Path, expected: &str, prior: Option<&str>) -> Result<()> {
    let parent = target
        .parent()
        .ok_or_else(|| invalid("Destino incompleto."))?;
    check_path(target)?;
    fs::create_dir_all(parent)?;
    let mut staged = NamedTempFile::new_in(parent)?;
    std::io::copy(&mut File::open(source)?, staged.as_file_mut())?;
    staged.as_file().sync_all()?;
    let staged = staged.into_temp_path();
    if hash_at(&staged, false)?.as_deref() != Some(expected)
        || hash_at(target, true)?.as_deref() != prior
    {
        return Err(invalid("El destino o su archivo temporal cambió.").into());
    }
    check_path(target)?;
    let from: Vec<u16> = staged.as_os_str().encode_wide().chain(Some(0)).collect();
    let to: Vec<u16> = target.as_os_str().encode_wide().chain(Some(0)).collect();
    let mut flags = MOVEFILE_WRITE_THROUGH;
    if prior.is_some() {
        flags |= MOVEFILE_REPLACE_EXISTING;
    }
    // Both paths have been bounded to ordinary files. Windows performs the same-volume rename.
    if unsafe { MoveFileExW(from.as_ptr(), to.as_ptr(), flags) } == 0 {
        return Err(std::io::Error::last_os_error().into());
    }
    Ok(())
}

fn allowed(scope: Scope, name: &str) -> bool {
    match scope {
        Scope::Game => crate::archive::csp_allowed(name) || crate::archive::pure_allowed(name),
        Scope::Config => name == WEATHER || SETTINGS.iter().any(|item| item.file == name),
    }
}
fn target(ac: &Installation, scope: Scope, name: &str) -> Result<PathBuf> {
    if !allowed(scope, name) {
        return Err(invalid("Destino fuera de la lista de archivos permitidos.").into());
    }
    under(
        match scope {
            Scope::Game => &ac.game,
            Scope::Config => &ac.config,
        },
        name,
    )
}
fn identity(ac: &Installation) -> String {
    hash_bytes(
        format!("{}\n{}", ac.game.display(), ac.config.display())
            .to_uppercase()
            .as_bytes(),
    )
}
fn slot(index: usize) -> String {
    format!("{index:05}")
}
fn is_started(root: &Path, index: usize) -> Result<bool> {
    Ok(under(root, &format!("started/{}", slot(index)))?.is_file())
}
fn write_new(path: &Path, bytes: &[u8]) -> Result<()> {
    copy_reader(bytes, path)
}
fn copy_new(source: &Path, path: &Path) -> Result<()> {
    copy_reader(File::open(source)?, path)
}
fn copy_reader(mut source: impl Read, path: &Path) -> Result<()> {
    check_path(path)?;
    if let Some(parent) = path.parent() {
        fs::create_dir_all(parent)?;
    }
    let mut file = OpenOptions::new().write(true).create_new(true).open(path)?;
    std::io::copy(&mut source, &mut file)?;
    file.flush()?;
    file.sync_all()?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn fallo_en_segundo_archivo_restaura_el_primero() -> Result<()> {
        let temp = tempfile::tempdir()?;
        let ac = Installation {
            game: temp.path().join("game"),
            config: temp.path().join("cfg"),
        };
        fs::create_dir_all(&ac.game)?;
        fs::create_dir_all(ac.config.join("extension"))?;
        fs::write(ac.game.join("acs.exe"), b"fixture")?;
        let original = b"[POST_PROCESS]\r\nQUALITY=1\r\n";
        let video = ac.config.join(VIDEO);
        let extra = ac.config.join("extension/extra_fx.ini");
        fs::write(&video, original)?;
        let mut plan = Plan::new(ac.clone(), "Prueba de restauracion", Guard::None)?;
        plan.setting(
            VIDEO,
            Some(original),
            b"[POST_PROCESS]\r\nQUALITY=3\r\n".to_vec(),
        )?;
        plan.setting(
            "extension/extra_fx.ini",
            None,
            b"[BASIC]\r\nENABLED=1\r\n".to_vec(),
        )?;
        assert_eq!(plan.changes.len(), 2);

        let service = Transactions::new(temp.path().join("backups"));
        let error = service
            .apply_with(
                plan,
                || Ok(()),
                |index| {
                    if index == 1 {
                        assert_ne!(fs::read(&video)?, original);
                        Err(std::io::Error::other("Fallo de copia simulado").into())
                    } else {
                        Ok(())
                    }
                },
            )
            .unwrap_err();
        assert!(error.to_string().contains("Se revirtieron"));
        assert_eq!(fs::read(video)?, original);
        assert!(!extra.exists());
        assert!(service.available(&ac)?.is_empty());
        Ok(())
    }
}
