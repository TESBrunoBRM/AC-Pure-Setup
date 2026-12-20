use crate::Result;
use crate::files::{hash_at, invalid, small, under};
use crate::steam::Installation;
use serde::{Deserialize, Deserializer, Serialize, de};
use std::collections::BTreeMap;
use std::path::Path;

pub const VIDEO: &str = "video.ini";
pub const WEATHER: &str = "extension/weather_fx.ini";
pub const STOCK_WEATHER: &str = "extension/config/weather_fx.ini";
pub const CSP_MANIFEST: &str = "extension/config/data_manifest.ini";
pub const BASE_WEATHER: &str = "extension/weather/base/weather.lua";
pub const PREVIEW_DLL: &str = "178E3FEF2CC08ADE04BA37624F277DA07EDB0C633B2F4AF3D7695202C2E4C645";
const PUBLIC_DLL: &str = "6546FDF7854213DCC87A0B2BCB68155BEBCC0D7892D3BECB5795F310CBF24C6E";
const KNOWN_FILTERS: &[&str] = &[
    "Realism Ultra",
    "pure",
    "pureCandy",
    "pureHDR",
    "pureLinear",
    "pureVR",
    "default",
    "natural",
    "photographic",
];

#[derive(Debug)]
pub struct Ini {
    bom: bool,
    lines: Vec<String>,
}

impl Ini {
    pub fn parse(bytes: &[u8]) -> Result<Self> {
        let bom = bytes.starts_with(b"\xEF\xBB\xBF");
        let text = std::str::from_utf8(if bom { &bytes[3..] } else { bytes })?;
        Ok(Self {
            bom,
            lines: text.split_inclusive('\n').map(str::to_owned).collect(),
        })
    }

    pub fn load(root: &Path, name: &str, redirected_read: bool) -> Result<Option<Self>> {
        let search = if redirected_read {
            root.join(crate::files::relative(name)?)
        } else {
            under(root, name)?
        };
        match small(&search, 1024 * 1024) {
            Ok(data) => Ok(Some(Self::parse(&data)?)),
            Err(error)
                if error
                    .downcast_ref::<std::io::Error>()
                    .is_some_and(|e| e.kind() == std::io::ErrorKind::NotFound) =>
            {
                Ok(None)
            }
            Err(error) => Err(error),
        }
    }

    pub fn get(&self, section: &str, key: &str) -> Option<&str> {
        let (index, _) = self.locate(section, key)?;
        let (_, raw) = self.lines.get(index?)?.split_once('=')?;
        let (value, _) = split_comment(raw.trim_end_matches(['\r', '\n']));
        Some(value.trim().trim_matches(['\'', '"']))
    }

    pub fn effective<'a>(
        local: Option<&'a Self>,
        default: Option<&'a Self>,
        section: &str,
        key: &str,
    ) -> Option<&'a str> {
        match local {
            Some(ini) => match ini.locate(section, key) {
                Some((None, _)) => default.and_then(|ini| ini.get(section, key)),
                _ => ini.get(section, key),
            },
            None => default.and_then(|ini| ini.get(section, key)),
        }
    }

    fn locate(&self, section: &str, key: &str) -> Option<(Option<usize>, Option<usize>)> {
        let mut inside = false;
        let mut header = None;
        let mut found = None;
        for (index, line) in self.lines.iter().enumerate() {
            let trimmed = line.trim();
            if let Some(title) = trimmed
                .strip_prefix('[')
                .and_then(|text| text.split_once(']'))
            {
                inside = title.0.trim().eq_ignore_ascii_case(section);
                if inside && header.replace(index).is_some() {
                    return None;
                }
            } else if inside
                && !trimmed.starts_with([';', '#'])
                && trimmed
                    .split_once('=')
                    .is_some_and(|(item, _)| item.trim().eq_ignore_ascii_case(key))
                && found.replace(index).is_some()
            {
                return None;
            }
        }
        Some((found, header))
    }

    pub fn write(&mut self, section: &str, key: &str, value: &str, may_add: bool) -> bool {
        let Some((item, header)) = self.locate(section, key) else {
            return false;
        };
        let newline =
            if self.lines.is_empty() || self.lines.iter().any(|line| line.ends_with("\r\n")) {
                "\r\n"
            } else {
                "\n"
            };
        if let Some(index) = item {
            let line = &self.lines[index];
            let (name, raw) = line.split_once('=').unwrap();
            let body = raw.trim_end_matches(['\r', '\n']);
            let eol = &raw[body.len()..];
            let (old, comment) = split_comment(body);
            let left = old.len() - old.trim_start().len();
            let mut right = old.trim_end().len();
            right = right.max(left);
            self.lines[index] = format!(
                "{name}={}{value}{}{comment}{eol}",
                &old[..left],
                &old[right..]
            );
        } else if may_add {
            if let Some(header) = header {
                if !self.lines[header].ends_with('\n') {
                    self.lines[header].push_str(newline);
                }
                self.lines
                    .insert(header + 1, format!("{key}={value}{newline}"));
            } else {
                if let Some(last) = self.lines.last_mut()
                    && !last.ends_with('\n')
                {
                    last.push_str(newline);
                }
                self.lines.push(format!("[{section}]{newline}"));
                self.lines.push(format!("{key}={value}{newline}"));
            }
        } else {
            return false;
        }
        true
    }

    pub fn bytes(&self) -> Vec<u8> {
        let mut output = if self.bom {
            b"\xef\xbb\xbf".to_vec()
        } else {
            Vec::new()
        };
        for line in &self.lines {
            output.extend_from_slice(line.as_bytes());
        }
        output
    }
}

fn split_comment(text: &str) -> (&str, &str) {
    let mut quote = None;
    for (index, c) in text.char_indices() {
        if quote == Some(c) {
            quote = None;
        } else if quote.is_none() {
            if matches!(c, '"' | '\'') {
                quote = Some(c);
            }
            if matches!(c, '#' | ';') {
                return (&text[..index], &text[index..]);
            }
        }
    }
    (text, "")
}

#[derive(Clone, Default, Debug, Deserialize, Serialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Profile {
    pub schema: u32,
    pub csp: Option<String>,
    pub csp_build: Option<u32>,
    pub gamma: Option<String>,
    pub lcs: Option<String>,
    pub style: Option<String>,
    pub weather_fx: Option<bool>,
    pub controller: Option<String>,
    pub filter: Option<String>,
    pub filter_sha256: Option<String>,
    #[serde(deserialize_with = "unique_values")]
    pub visual: BTreeMap<String, f64>,
}

fn unique_values<'de, D: Deserializer<'de>>(
    deserializer: D,
) -> std::result::Result<BTreeMap<String, f64>, D::Error> {
    struct Unique;
    impl<'de> de::Visitor<'de> for Unique {
        type Value = BTreeMap<String, f64>;
        fn expecting(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
            f.write_str("ajustes visuales únicos")
        }
        fn visit_map<A: de::MapAccess<'de>>(
            self,
            mut map: A,
        ) -> std::result::Result<Self::Value, A::Error> {
            let mut values = BTreeMap::new();
            while let Some((key, value)) = map.next_entry()? {
                if values.insert(key, value).is_some() {
                    return Err(de::Error::custom("ajuste visual duplicado"));
                }
            }
            Ok(values)
        }
    }
    deserializer.deserialize_map(Unique)
}

impl Profile {
    pub fn bruno() -> Result<Self> {
        Self::parse(include_bytes!("../Config-de-BRUNO.json"))
    }
    pub fn load(path: &Path) -> Result<Self> {
        Self::parse(&small(path, 65536)?)
    }
    pub fn parse(bytes: &[u8]) -> Result<Self> {
        if bytes.len() > 65536 {
            return Err(invalid("El perfil supera el tamaño admitido.").into());
        }
        let profile: Self = serde_json::from_slice(bytes)?;
        if profile.schema != 1
            || [&profile.csp, &profile.gamma, &profile.lcs]
                .into_iter()
                .flatten()
                .any(|value| !version(value))
            || profile
                .csp_build
                .is_some_and(|build| !(1..=99999).contains(&build))
            || !matches!(
                profile.style.as_deref(),
                None | Some("Gamma" | "LCS" | "Estándar" | "Sol")
            )
            || !matches!(
                profile.controller.as_deref(),
                None | Some("Pure" | "Pure Static" | "Estándar")
            )
            || profile.filter.as_deref().is_some_and(|name| {
                !KNOWN_FILTERS.contains(&name) || profile.filter_sha256.is_none()
            })
            || profile
                .filter_sha256
                .as_deref()
                .is_some_and(|value| !valid_hash(value))
            || profile.visual.iter().any(|(key, value)| {
                !SETTINGS
                    .iter()
                    .any(|item| item.label == key && item.accepts(*value))
            })
        {
            return Err(
                invalid("El JSON no es un perfil portátil válido de AC Pure Setup.").into(),
            );
        }
        Ok(profile)
    }

    pub fn json(&self) -> Result<Vec<u8>> {
        Ok(serde_json::to_vec_pretty(self)?)
    }
}

pub fn valid_hash(text: &str) -> bool {
    text.len() == 64 && text.bytes().all(|c| matches!(c, b'0'..=b'9' | b'A'..=b'F'))
}

fn version(text: &str) -> bool {
    let (base, preview) = text
        .split_once("-preview")
        .map_or((text, None), |(a, b)| (a, Some(b)));
    let pieces: Vec<_> = base.split('.').collect();
    (2..=3).contains(&pieces.len())
        && pieces.iter().enumerate().all(|(i, value)| {
            !value.is_empty()
                && value.len() <= if i == 2 { 4 } else { 3 }
                && value.bytes().all(|c| c.is_ascii_digit())
        })
        && preview.is_none_or(|value| {
            !value.is_empty() && value.len() <= 5 && value.bytes().all(|c| c.is_ascii_digit())
        })
}

#[derive(Clone, Debug)]
pub struct Diagnosis {
    pub profile: Profile,
    pub csp_clues: bool,
    pub gamma_files: bool,
    pub lcs_files: bool,
    pub sol_files: bool,
    pub sol_version: Option<String>,
    pub weather_files: bool,
    pub exact_preview: bool,
    pub local_filter: Option<String>,
}

impl Diagnosis {
    pub fn allows_pure(&self) -> bool {
        self.exact_preview
            && self.weather_files
            && !self.gamma_files
            && !self.lcs_files
            && !self.sol_files
    }

    pub fn report(&self, status: &str) -> Result<Vec<u8>> {
        let game_check = match status {
            "Confirmado por el usuario" | "El usuario informó un fallo" => status,
            _ => "Pendiente",
        };
        Ok(serde_json::to_vec_pretty(&serde_json::json!({
            "app":"AC Pure Setup Rust", "steamApp":244210, "profile":self.profile,
            "evidencias": {"csp":self.csp_clues,"gamma":self.gamma_files,"lcs":self.lcs_files,
                "sol":self.sol_files,"solVersion":self.sol_version,"weatherFx":self.weather_files},
            "verificacionEnJuego":game_check
        }))?)
    }
}

pub fn inspect(ac: &Installation) -> Result<Diagnosis> {
    ac.validate()?;
    let manifest = Ini::load(&ac.game, CSP_MANIFEST, false)?;
    let dll = hash_at(&under(&ac.game, "dwrite.dll")?, false)?;
    let exact_preview = dll.as_deref() == Some(PREVIEW_DLL)
        && manifest
            .as_ref()
            .and_then(|i| i.get("VERSION", "SHADERS_PATCH"))
            == Some("0.3.0-preview675")
        && manifest
            .as_ref()
            .and_then(|i| i.get("VERSION", "SHADERS_PATCH_BUILD"))
            == Some("4210");
    let public = dll.as_deref() == Some(PUBLIC_DLL)
        && manifest
            .as_ref()
            .and_then(|i| i.get("VERSION", "SHADERS_PATCH"))
            == Some("0.2.11")
        && manifest
            .as_ref()
            .and_then(|i| i.get("VERSION", "SHADERS_PATCH_BUILD"))
            == Some("3465");
    let (csp, csp_build) = if exact_preview {
        (Some("0.3.0-preview675".into()), Some(4210))
    } else if public {
        (Some("0.2.11".into()), Some(3465))
    } else {
        (None, None)
    };
    let gamma_files = under(&ac.game, "extension/weather/pure/weather.lua")?.is_file();
    let lcs_files = under(&ac.game, "extension/weather/Pure LCS/weather.lua")?.is_file();
    let sol_style = under(&ac.game, "extension/weather/sol/weather.lua")?.is_file();
    let sol_files =
        sol_style || under(&ac.game, "extension/weather-controllers/sol/controller.lua")?.is_file();
    let gamma = if gamma_files {
        theme(ac, "pure", "Pure Gamma", Some("Peter Boese"))?
    } else {
        None
    };
    let lcs = if lcs_files {
        theme(ac, "Pure LCS", "Pure LCS", Some("x4fab/PeterBoese"))?
    } else {
        None
    };
    let sol_version = if sol_style {
        theme(ac, "sol", "Sol", None)?
    } else {
        None
    };
    let overrides = Ini::load(&ac.config, WEATHER, true)?;
    let default = Ini::load(&ac.game, STOCK_WEATHER, false)?;
    let base = under(&ac.game, BASE_WEATHER)?.is_file();
    let weather_files = dll.is_some() && default.is_some() && base;
    let effective = |key| Ini::effective(overrides.as_ref(), default.as_ref(), "BASIC", key);
    let style = match effective("IMPLEMENTATION") {
        Some("pure") if gamma_files => Some("Gamma"),
        Some("Pure LCS") if lcs_files => Some("LCS"),
        Some("sol") if sol_style => Some("Sol"),
        Some("base") if base => Some("Estándar"),
        _ => None,
    }
    .map(str::to_owned);
    let controller = match effective("CONTROLLER") {
        Some("pureCtrl") if has_controller(ac, "pureCtrl", "Pure")? => Some("Pure"),
        Some("pureCtrl static") if has_controller(ac, "pureCtrl static", "Pure Static")? => {
            Some("Pure Static")
        }
        Some("base")
            if under(
                &ac.game,
                "extension/weather-controllers/base/controller.lua",
            )?
            .is_file() =>
        {
            Some("Estándar")
        }
        _ => None,
    }
    .map(str::to_owned);
    let weather_fx = if weather_files {
        match effective("ENABLED") {
            Some("1") => Some(true),
            Some("0") => Some(false),
            _ => None,
        }
    } else {
        None
    };
    let video = Ini::load(&ac.config, VIDEO, true)?;
    let local_filter = video
        .as_ref()
        .and_then(|i| i.get("POST_PROCESS", "FILTER"))
        .map(str::to_owned);
    let filter_sha256 = match local_filter.as_deref().filter(|name| filter_id(name)) {
        Some(name) => hash_at(
            &under(&ac.game, &format!("system/cfg/ppfilters/{name}.ini"))?,
            false,
        )?,
        None => None,
    };
    let filter = local_filter
        .clone()
        .filter(|name| KNOWN_FILTERS.contains(&name.as_str()) && filter_sha256.is_some());
    let mut visual = BTreeMap::new();
    let mut cache = BTreeMap::new();
    for item in SETTINGS {
        if !cache.contains_key(item.file) {
            cache.insert(
                item.file,
                (
                    Ini::load(&ac.config, item.file, true)?,
                    if item.file == VIDEO {
                        None
                    } else {
                        stock_setting(ac, item.file)?
                    },
                ),
            );
        }
        let (local, stock) = &cache[item.file];
        if let Some(raw) = Ini::effective(local.as_ref(), stock.as_ref(), item.section, item.key)
            && let Ok(value) = raw.parse()
            && item.accepts(value)
        {
            visual.insert(item.label.to_owned(), value);
        }
    }
    let profile = Profile {
        schema: 1,
        csp,
        csp_build,
        gamma,
        lcs,
        style,
        weather_fx,
        controller,
        filter,
        filter_sha256,
        visual,
    };
    Ok(Diagnosis {
        profile,
        csp_clues: dll.is_some() || manifest.is_some(),
        gamma_files,
        lcs_files,
        sol_files,
        sol_version,
        weather_files,
        exact_preview,
        local_filter,
    })
}

fn filter_id(name: &str) -> bool {
    !name.is_empty()
        && name.len() <= 76
        && name.chars().next().is_some_and(char::is_alphanumeric)
        && name
            .chars()
            .all(|c| c.is_alphanumeric() || " _&().-".contains(c))
}

fn theme(ac: &Installation, id: &str, label: &str, author: Option<&str>) -> Result<Option<String>> {
    let ini = Ini::load(
        &ac.game,
        &format!("extension/weather/{id}/manifest.ini"),
        false,
    )?;
    Ok(ini
        .as_ref()
        .filter(|i| {
            i.get("ABOUT", "NAME") == Some(label)
                && author.is_none_or(|name| i.get("ABOUT", "AUTHOR") == Some(name))
        })
        .and_then(|i| i.get("ABOUT", "VERSION"))
        .filter(|value| version(value))
        .map(str::to_owned))
}

pub fn has_controller(ac: &Installation, id: &str, label: &str) -> Result<bool> {
    let prefix = format!("extension/weather-controllers/{id}");
    Ok(
        under(&ac.game, &format!("{prefix}/controller.lua"))?.is_file()
            && Ini::load(&ac.game, &format!("{prefix}/manifest.ini"), false)?.is_some_and(|i| {
                i.get("ABOUT", "NAME") == Some(label)
                    && i.get("ABOUT", "AUTHOR") == Some("Peter Boese")
            }),
    )
}

pub fn stock_setting(ac: &Installation, name: &str) -> Result<Option<Ini>> {
    let name = name
        .strip_prefix("extension/")
        .ok_or_else(|| invalid("Ajuste CSP desconocido."))?;
    Ini::load(&ac.game, &format!("extension/config/{name}"), false)
}

pub struct VisualSetting {
    pub label: &'static str,
    pub file: &'static str,
    pub section: &'static str,
    pub key: &'static str,
    pub min: f64,
    pub max: f64,
    pub compare_only: bool,
}

impl VisualSetting {
    pub fn accepts(&self, value: f64) -> bool {
        (self.min..=self.max).contains(&value) && (self.key == "SCALE" || value.fract() == 0.0)
    }
}

include!("settings.rs");
