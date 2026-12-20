use crate::Result;
use crate::config::{self, BASE_WEATHER, CSP_MANIFEST, Ini, Profile, WEATHER};
use crate::files::{check_path, hash, invalid, relative, under};
use crate::steam::Installation;
use crate::transaction::{Guard, Plan, Scope, profile_settings};
use std::collections::BTreeMap;
use std::fs::File;
use std::io::{Read, Seek, SeekFrom, Write};
use std::os::windows::fs::OpenOptionsExt;
use std::path::{Path, PathBuf};
use std::time::Duration;
use zip::ZipArchive;

pub const CSP_URL: &str = "https://acstuff.club/patch/?get=0.2.11";
pub const CSP_HASH: &str = "0729CCAEBB403A7A6D1C40516990DA8116CB5F56EEA4C1FE0BDD29863A5A6FFB";
pub const PURE_HASH: &str = "CE89E2CFAF04C264AE29EC46E1F65C6BA6EC4732BB2EC578AA7F3C7167D36AB0";
const MAXIMUM_CSP: u64 = 160 * 1024 * 1024;
const PURE_SIZE: u64 = 2807126274;
const PURE_PREFIX: &str = "Pure 3.21/";
const CSP_DIRS: &[&str] = &[
    "extension/config/",
    "extension/internal/",
    "extension/lua/",
    "extension/sfx/",
    "extension/textures/",
    "extension/weather/",
    "extension/weather-controllers/",
];
const PURE_DIRS: &[&str] = &[
    "apps/lua/PureConfig/",
    "apps/lua/PurePlanner/",
    "apps/lua/PurePP/",
    "extension/config-ext/Pure/",
    "extension/config-ext/PurePlanner/",
    "extension/config-ext/PureShaders/",
    "extension/lua/pp-filters/pure/",
    "extension/weather/pure/",
    "extension/weather/Pure LCS/",
    "extension/weather-controllers/pureCtrl/",
    "extension/weather-controllers/pureCtrl static/",
    "system/cfg/ppfilters/pure_scripts/",
    "system/cfg/ppfilters/purelcs_scripts/",
];
const PURE_WEATHER: &[&str] = &[
    "00_no_clouds",
    "01_clear",
    "02_few_clouds",
    "03_scattered_clouds",
    "04_windy",
    "05_broken_clouds",
    "06_overcast",
    "11_mist",
    "12_fog",
    "21_haze",
    "22_dust",
    "23_sand",
    "24_smoke",
    "31_light_drizzle",
    "32_drizzle",
    "33_heavy_drizzle",
    "34_light_rain",
    "35_rain",
    "36_heavy_rain",
    "41_light_thunderstorm",
    "42_thunderstorm",
    "43_heavy_thunderstorm",
    "44_squalls",
    "45_tornado",
    "46_hurricane",
    "51_light_snow",
    "52_snow",
    "53_heavy_snow",
    "54_light_sleet",
    "55_sleet",
    "56_heavy_sleet",
    "57_hail",
];

pub fn csp_allowed(path: &str) -> bool {
    matches!(path, "dwrite.dll" | "extension/shaders.zip")
        || CSP_DIRS.iter().any(|prefix| path.starts_with(prefix))
}

pub fn pure_allowed(path: &str) -> bool {
    let exact = matches!(
        path,
        "content/gui/icons/Sol Planner_OFF.png"
            | "content/gui/icons/Sol Planner_ON.png"
            | "system/cfg/ppfilters/pure.ini"
            | "system/cfg/ppfilters/pureCandy.ini"
            | "system/cfg/ppfilters/pureHDR.ini"
            | "system/cfg/ppfilters/pureLinear.ini"
            | "system/cfg/ppfilters/pureVR.ini"
    );
    exact
        || PURE_DIRS.iter().any(|prefix| path.starts_with(prefix))
        || path
            .strip_prefix("content/weather/sol_")
            .and_then(|tail| tail.split_once('/'))
            .is_some_and(|(prefix, _)| PURE_WEATHER.contains(&prefix))
}

pub fn download_csp(ac: Installation) -> Result<Plan> {
    let diagnosis = config::inspect(&ac)?;
    if diagnosis.csp_clues || diagnosis.sol_files || diagnosis.gamma_files || diagnosis.lcs_files {
        return Err(invalid("Ya existen archivos de CSP, Pure o Sol. La alternativa pública conserva esa instalación.").into());
    }
    let policy = ureq::config::Config::builder()
        .max_redirects(0)
        .timeout_global(Some(Duration::from_secs(480)))
        .tls_config(
            ureq::tls::TlsConfig::builder()
                .provider(ureq::tls::TlsProvider::NativeTls)
                .root_certs(ureq::tls::RootCerts::PlatformVerifier)
                .build(),
        )
        .build();
    let agent = ureq::Agent::new_with_config(policy);
    let response = agent.get(CSP_URL).call()?;
    let media = response
        .headers()
        .get("content-type")
        .and_then(|value| value.to_str().ok());
    if response.status().as_u16() != 200
        || media.and_then(|text| text.split(';').next()) != Some("application/zip")
    {
        return Err(invalid("AC Stuff no devolvió el ZIP esperado.").into());
    }
    let dir = tempfile::Builder::new()
        .prefix("ac-pure-rust-csp-")
        .tempdir()?;
    let path = under(dir.path(), "csp.zip")?;
    let mut output = File::create_new(&path)?;
    let reader = response.into_body().into_reader();
    if std::io::copy(&mut reader.take(MAXIMUM_CSP + 1), &mut output)? > MAXIMUM_CSP {
        return Err(invalid("La descarga supera el límite de CSP.").into());
    }
    output.flush()?;
    drop(output);
    prepare_csp(ac, &path)
}

pub fn prepare_csp(ac: Installation, path: &Path) -> Result<Plan> {
    let diagnosis = config::inspect(&ac)?;
    if diagnosis.csp_clues || diagnosis.sol_files || diagnosis.gamma_files || diagnosis.lcs_files {
        return Err(invalid(
            "Ya existen archivos de CSP, Pure o Sol. Se conserva esa instalación.",
        )
        .into());
    }
    let mut archive = verified(path, CSP_HASH, MAXIMUM_CSP, false)?;
    let mut entries = inspect_entries(&mut archive)?;
    for needed in ["dwrite.dll", CSP_MANIFEST, BASE_WEATHER] {
        if !entries.iter().any(|x| x.name == needed) {
            return Err(invalid("El ZIP de CSP no tiene los archivos esperados.").into());
        }
    }
    if entries.iter().any(|x| !csp_allowed(&x.name)) {
        return Err(invalid("Un archivo de CSP salió del alcance revisado.").into());
    }
    entries.sort_by_key(|entry| entry.name == "dwrite.dll");
    let mut plan = Plan::new(ac, "CSP público 0.2.11", Guard::FreeCsp)?;
    plan.notes.push("ZIP oficial de AC Stuff y huella verificados. La vista previa muestra solo los archivos que se crearán.".into());
    for item in entries {
        plan.stage_new(
            Scope::Game,
            &item.name,
            archive.by_index(item.index)?,
            item.size,
        )?;
    }
    match under(&plan.ac.config, WEATHER) {
        Ok(path) if !path.exists() => {
            let bytes =
                b"[BASIC]\r\nENABLED=1\r\nIMPLEMENTATION=base\r\nCONTROLLER=base\r\n".to_vec();
            plan.setting(WEATHER, None, bytes)?;
            plan.notes
                .push("Incluye Weather FX con estilo y controlador Default.".into());
        }
        _ => plan.notes.push(
            "Se conserva el clima existente. Selecciona Default en Content Manager si corresponde."
                .into(),
        ),
    }
    Ok(plan)
}

pub fn locate_pure() -> Option<PathBuf> {
    let base = std::env::current_exe()
        .ok()
        .and_then(|file| file.parent().map(Path::to_owned));
    let mut places = Vec::new();
    if let Some(base) = base {
        places.push(base.join("Paquetes"));
        places.push(base);
    }
    if let Some(downloads) = dirs::download_dir() {
        places.push(downloads);
    }
    places.into_iter().find_map(|place| {
        if check_path(&place).is_err() {
            return None;
        }
        std::fs::read_dir(place)
            .ok()?
            .filter_map(|entry| entry.ok())
            .find_map(|entry| {
                let path = entry.path();
                if !path
                    .extension()
                    .is_some_and(|ext| ext.eq_ignore_ascii_case("zip"))
                {
                    return None;
                }
                let info = entry.metadata().ok()?;
                if !info.is_file() || info.len() != PURE_SIZE {
                    return None;
                }
                verified(&path, PURE_HASH, PURE_SIZE, true)
                    .ok()
                    .map(|_| path)
            })
    })
}

pub fn prepare_pure(ac: Installation, profile: &Profile, path: &Path) -> Result<Plan> {
    let installed = config::inspect(&ac)?;
    if !installed.allows_pure()
        || profile.style.as_deref() != Some("Gamma")
        || profile.gamma.as_deref() != Some("3.21")
        || profile.csp.as_deref() != Some("0.3.0-preview675")
        || profile.csp_build != Some(4210)
    {
        return Err(invalid("La instalación automática requiere el CSP Preview 675 exacto, Weather FX y el perfil Gamma, con Pure y Sol ausentes.").into());
    }
    let mut archive = verified(path, PURE_HASH, PURE_SIZE, true)?;
    let entries = inspect_entries(&mut archive)?;
    let mut matching = Vec::new();
    for entry in entries {
        if let Some(path) = entry.name.strip_prefix(PURE_PREFIX)
            && ["apps/", "content/", "extension/", "system/"]
                .iter()
                .any(|root| path.starts_with(root))
        {
            if !pure_allowed(path) {
                return Err(invalid(
                    "El ZIP de Pure contiene un archivo fuera del alcance revisado.",
                )
                .into());
            }
            let _ = under(&ac.game, path)?;
            matching.push(entry);
        }
    }
    if matching.len() != 759 {
        return Err(
            invalid("El ZIP de Pure no coincide con la distribución Highres revisada.").into(),
        );
    }
    let mut plan = Plan::new(
        ac,
        "Instalar Pure Gamma y aplicar el perfil",
        Guard::NewPure,
    )?;
    plan.notes.push("ZIP local Pure 3.21 Highres y CSP Preview 675 verificados. Los scripts de desinstalación quedan fuera del plan.".into());
    plan.notes
        .push("Comprueba el resultado en una Práctica offline en este equipo.".into());
    for entry in matching {
        let path = entry.name.strip_prefix(PURE_PREFIX).unwrap();
        plan.stage_new(
            Scope::Game,
            path,
            archive.by_index(entry.index)?,
            entry.size,
        )?;
    }
    profile_settings(&mut plan, profile, &installed, true)?;
    Ok(plan)
}

pub fn review_zip(path: &Path) -> Result<String> {
    check_path(path)?;
    let file = File::open(path)?;
    let mut archive = ZipArchive::new(file)?;
    let entries = inspect_entries(&mut archive)?;
    let manifest = entries.iter().find(|entry| {
        entry.name == CSP_MANIFEST || entry.name == "Pure 3.21/extension/weather/pure/manifest.ini"
    });
    if let Some(entry) = manifest
        && entry.size <= 1024 * 1024
    {
        let mut bytes = Vec::new();
        archive
            .by_index(entry.index)?
            .take(1024 * 1024 + 1)
            .read_to_end(&mut bytes)?;
        if bytes.len() as u64 == entry.size {
            let ini = Ini::parse(&bytes)?;
            let declared = ini
                .get("VERSION", "SHADERS_PATCH")
                .or_else(|| ini.get("ABOUT", "VERSION"));
            if let Some(value) = declared
                && value
                    .bytes()
                    .all(|c| c.is_ascii_alphanumeric() || matches!(c, b'-' | b'.'))
                && value.len() <= 24
            {
                return Ok(format!(
                    "{} archivos. Versión declarada: {value}. La declaración no acredita procedencia ni compatibilidad.",
                    entries.len()
                ));
            }
        }
    }
    Ok(format!(
        "{} archivos. Versión sin confirmar. Consulta la publicación oficial!",
        entries.len()
    ))
}

fn verified(path: &Path, expected: &str, limit: u64, exact: bool) -> Result<ZipArchive<File>> {
    check_path(path)?;
    let mut input = std::fs::OpenOptions::new()
        .read(true)
        .share_mode(1)
        .open(path)?;
    let length = input.metadata()?.len();
    if length > limit || exact && length != limit || hash(&mut input)? != expected {
        return Err(invalid(
            "La huella o el tamaño del ZIP no coincide con la edición oficial admitida.",
        )
        .into());
    }
    input.seek(SeekFrom::Start(0))?;
    Ok(ZipArchive::new(input)?)
}

struct Entry {
    name: String,
    index: usize,
    size: u64,
}

fn inspect_entries<R: Read + Seek>(archive: &mut ZipArchive<R>) -> Result<Vec<Entry>> {
    if archive.len() > 20_000 {
        return Err(invalid("El ZIP contiene demasiadas entradas.").into());
    }
    let mut paths = BTreeMap::new();
    let mut result = Vec::new();
    let mut total: u64 = 0;
    for index in 0..archive.len() {
        let entry = archive.by_index_raw(index)?;
        let raw = entry.name()?;
        let folder = raw.ends_with('/');
        let mode = entry.unix_mode().unwrap_or(0) & 0xF000;
        if entry.is_symlink()
            || !matches!(mode, 0 | 0x8000 | 0x4000)
            || folder && (mode == 0x8000 || entry.size() != 0)
            || !folder && mode == 0x4000
        {
            return Err(invalid("El ZIP contiene enlaces o entradas especiales.").into());
        }
        let name = relative(raw.strip_suffix('/').unwrap_or(&raw))?;
        for (offset, _) in name.match_indices('/') {
            register(&mut paths, &name[..offset], true, false)?;
        }
        register(&mut paths, name, folder, true)?;
        if !folder {
            let size = entry.size();
            total = total
                .checked_add(size)
                .ok_or_else(|| invalid("Tamaño de ZIP inválido."))?;
            if size > 4 * 1024 * 1024 * 1024 || total > 16 * 1024 * 1024 * 1024 {
                return Err(invalid("El tamaño descomprimido supera el límite admitido.").into());
            }
            result.push(Entry {
                index,
                name: name.to_owned(),
                size,
            });
        }
    }
    Ok(result)
}

fn register(
    paths: &mut BTreeMap<String, (String, bool, bool)>,
    name: &str,
    folder: bool,
    explicit: bool,
) -> Result<()> {
    let key = name.to_lowercase();
    if let Some((saved, dir, existed)) = paths.get_mut(&key) {
        if saved != name || *dir != folder || (*existed && explicit) {
            return Err(invalid("El ZIP contiene nombres duplicados o ambiguos.").into());
        }
        *existed |= explicit;
    } else {
        paths.insert(key, (name.to_owned(), folder, explicit));
    }
    Ok(())
}
