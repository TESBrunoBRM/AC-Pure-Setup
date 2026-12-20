use crate::Result;
use crate::files::{invalid, plain_file, relative, small};
use std::collections::{BTreeMap, BTreeSet};
use std::path::{Path, PathBuf};
use windows_sys::Win32::Foundation::{CloseHandle, INVALID_HANDLE_VALUE};
use windows_sys::Win32::System::Diagnostics::ToolHelp::{
    CreateToolhelp32Snapshot, PROCESSENTRY32W, Process32FirstW, Process32NextW, TH32CS_SNAPPROCESS,
};
use winreg::{RegKey, enums::*};

#[derive(Clone, Debug)]
pub struct Installation {
    pub game: PathBuf,
    pub config: PathBuf,
}

impl Installation {
    pub fn windows(game: PathBuf) -> Result<Self> {
        let config = dirs::document_dir()
            .ok_or_else(|| invalid("No se encontró la carpeta Documentos de Windows."))?
            .join("Assetto Corsa")
            .join("cfg");
        let installation = Self { game, config };
        installation.validate()?;
        Ok(installation)
    }

    pub fn validate(&self) -> Result<()> {
        if !plain_file(&self.game, "acs.exe")? {
            return Err(invalid(
                "Selecciona la carpeta de Assetto Corsa original que contiene acs.exe.",
            )
            .into());
        }
        Ok(())
    }
}

pub fn find_steam() -> Vec<PathBuf> {
    let mut roots = Vec::new();
    for (hive, path, value) in [
        (HKEY_CURRENT_USER, r"Software\Valve\Steam", "SteamPath"),
        (
            HKEY_LOCAL_MACHINE,
            r"SOFTWARE\WOW6432Node\Valve\Steam",
            "InstallPath",
        ),
        (HKEY_LOCAL_MACHINE, r"SOFTWARE\Valve\Steam", "InstallPath"),
    ] {
        let steam = RegKey::predef(hive)
            .open_subkey(path)
            .and_then(|key| key.get_value::<String, _>(value));
        if let Ok(steam) = steam {
            roots.push(PathBuf::from(steam));
        }
    }
    if let Some(programs) = std::env::var_os("ProgramFiles(x86)") {
        roots.push(PathBuf::from(programs).join("Steam"));
    }
    locate(&roots)
}

pub fn locate(roots: &[PathBuf]) -> Vec<PathBuf> {
    let mut libraries = BTreeSet::new();
    for steam in roots.iter().filter(|root| root.is_absolute()) {
        libraries.insert(steam.clone());
        let path = steam.join("steamapps").join("libraryfolders.vdf");
        if let Ok(vdf) = load(&path)
            && let Some(Value::Map(items)) = vdf.get("libraryfolders")
        {
            for (key, item) in items {
                if key.parse::<u32>().is_err() {
                    continue;
                }
                let directory = match item {
                    Value::Text(path) => Some(path),
                    Value::Map(meta) => text(meta, "path"),
                };
                if let Some(path) = directory.map(PathBuf::from).filter(|p| p.is_absolute()) {
                    libraries.insert(path);
                }
            }
        }
    }
    libraries
        .into_iter()
        .filter_map(|library| {
            let steamapps = library.join("steamapps");
            let data = load(&steamapps.join("appmanifest_244210.acf")).ok()?;
            let Value::Map(metadata) = data.get("AppState")? else {
                return None;
            };
            if text(metadata, "appid")?.as_str() != "244210" {
                return None;
            }
            let folder = relative(text(metadata, "installdir")?).ok()?;
            if folder.contains('/') {
                return None;
            }
            let game = steamapps.join("common").join(folder);
            plain_file(&game, "acs.exe")
                .ok()
                .filter(|exists| *exists)
                .map(|_| game)
        })
        .collect::<BTreeSet<_>>()
        .into_iter()
        .collect()
}

type Map = BTreeMap<String, Value>;
enum Value {
    Text(String),
    Map(Map),
}

fn text<'a>(data: &'a Map, key: &str) -> Option<&'a String> {
    match data.get(key)? {
        Value::Text(value) => Some(value),
        _ => None,
    }
}

fn load(path: &Path) -> Result<Map> {
    let data = String::from_utf8(small(path, 2 * 1024 * 1024)?)?;
    let mut parser = Parser(data.trim_start_matches('\u{feff}'));
    parser.object(false, 0)
}

struct Parser<'a>(&'a str);
impl Parser<'_> {
    fn trim(&mut self) {
        loop {
            self.0 = self.0.trim_start();
            if !self.0.starts_with("//") {
                break;
            }
            self.0 = self.0.split_once('\n').map(|(_, rest)| rest).unwrap_or("");
        }
    }

    fn object(&mut self, nested: bool, depth: u8) -> Result<Map> {
        if depth > 24 {
            return Err(invalid("VDF demasiado profundo.").into());
        }
        let mut data = BTreeMap::new();
        loop {
            self.trim();
            if !nested && self.0.is_empty() {
                return Ok(data);
            }
            if nested && self.0.starts_with('}') {
                self.0 = &self.0[1..];
                return Ok(data);
            }
            let key = self.string()?;
            self.trim();
            let value = if self.0.starts_with('{') {
                self.0 = &self.0[1..];
                Value::Map(self.object(true, depth + 1)?)
            } else {
                Value::Text(self.string()?)
            };
            if data.insert(key, value).is_some() {
                return Err(invalid("VDF con claves duplicadas.").into());
            }
        }
    }

    fn string(&mut self) -> Result<String> {
        self.0 = self
            .0
            .strip_prefix('"')
            .ok_or_else(|| invalid("VDF sin comillas."))?;
        let mut result = String::new();
        let mut chars = self.0.char_indices().peekable();
        while let Some((index, c)) = chars.next() {
            if c == '"' {
                self.0 = &self.0[index + 1..];
                return Ok(result);
            }
            if c == '\\'
                && chars
                    .peek()
                    .is_some_and(|(_, next)| matches!(next, '\\' | '"'))
            {
                result.push(chars.next().unwrap().1);
            } else {
                result.push(c);
            }
        }
        Err(invalid("VDF incompleto.").into())
    }
}

pub fn require_closed() -> Result<()> {
    // The handle belongs to this function and each entry is initialized before Windows writes to it.
    let snapshot = unsafe { CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0) };
    if snapshot == INVALID_HANDLE_VALUE {
        return Err(std::io::Error::last_os_error().into());
    }
    let mut entry: PROCESSENTRY32W = unsafe { std::mem::zeroed() };
    entry.dwSize = std::mem::size_of::<PROCESSENTRY32W>() as u32;
    let mut exists = unsafe { Process32FirstW(snapshot, &mut entry) } != 0;
    if !exists {
        let error = std::io::Error::last_os_error();
        unsafe { CloseHandle(snapshot) };
        return Err(error.into());
    }
    let mut game_open = false;
    while exists {
        let end = entry
            .szExeFile
            .iter()
            .position(|c| *c == 0)
            .unwrap_or(entry.szExeFile.len());
        let name = String::from_utf16_lossy(&entry.szExeFile[..end])
            .to_ascii_lowercase()
            .replace([' ', '-', '_'], "");
        if matches!(
            name.as_str(),
            "acs.exe" | "acsx86.exe" | "assettocorsa.exe" | "acshowroom.exe"
        ) || name.starts_with("contentmanager")
            || name.starts_with("actoolscontentmanager")
        {
            game_open = true;
            break;
        }
        exists = unsafe { Process32NextW(snapshot, &mut entry) } != 0;
    }
    unsafe { CloseHandle(snapshot) };
    if game_open {
        return Err(invalid("Cierra Assetto Corsa y Content Manager antes de continuar.").into());
    }
    Ok(())
}
