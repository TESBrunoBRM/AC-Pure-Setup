use crate::Result;
use sha2::{Digest, Sha256};
use std::fs::{self, File, Metadata, OpenOptions};
use std::io::{self, Read};
use std::os::windows::fs::{MetadataExt, OpenOptionsExt};
use std::path::{Path, PathBuf};

pub fn invalid(message: impl Into<String>) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, message.into())
}

pub fn relative(name: &str) -> Result<&str> {
    if name.len() > 420 || name.contains('\\') {
        return Err(invalid("La ruta relativa del paquete no es válida.").into());
    }
    for part in name.split('/') {
        let base = part
            .split('.')
            .next()
            .unwrap_or("")
            .trim_end()
            .to_ascii_uppercase();
        let reserved = matches!(
            base.as_str(),
            "CON" | "PRN" | "AUX" | "NUL" | "CLOCK$" | "CONIN$" | "CONOUT$"
        ) || ["COM", "LPT"].iter().any(|prefix| {
            matches!(
                base.strip_prefix(prefix),
                Some("1" | "2" | "3" | "4" | "5" | "6" | "7" | "8" | "9" | "¹" | "²" | "³")
            )
        });
        if part.is_empty()
            || part.len() > 255
            || part == "."
            || part == ".."
            || reserved
            || part.ends_with([' ', '.'])
            || part
                .chars()
                .any(|c| c.is_control() || ":*?<>|\"".contains(c))
        {
            return Err(
                invalid("El paquete contiene un destino absoluto, reservado o ambiguo.").into(),
            );
        }
    }
    Ok(name)
}

pub fn metadata(path: &Path) -> Result<Option<Metadata>> {
    match fs::symlink_metadata(path) {
        Ok(metadata) => Ok(Some(metadata)),
        Err(e) if e.kind() == io::ErrorKind::NotFound => Ok(None),
        Err(e) => Err(e.into()),
    }
}

pub fn check_path(path: &Path) -> Result<()> {
    if !path.is_absolute() {
        return Err(invalid("Selecciona una ubicación absoluta de Windows.").into());
    }
    for item in path.ancestors() {
        if let Some(stat) = metadata(item)? {
            if stat.file_attributes() & 0x400 != 0 {
                return Err(invalid("La ruta incluye un enlace o un punto de reanálisis.").into());
            }
            if item != path && !stat.is_dir() {
                return Err(invalid("Una sección de la ruta no es una carpeta.").into());
            }
        }
    }
    Ok(())
}

pub fn under(root: &Path, name: &str) -> Result<PathBuf> {
    let path = root.join(relative(name)?);
    check_path(&path)?;
    Ok(path)
}

pub fn hash(mut content: impl Read) -> Result<String> {
    let mut digest = Sha256::new();
    io::copy(&mut content, &mut digest)?;
    Ok(format!("{:X}", digest.finalize()))
}

pub fn hash_bytes(content: &[u8]) -> String {
    format!("{:X}", Sha256::digest(content))
}

pub fn hash_at(path: &Path, exclusive: bool) -> Result<Option<String>> {
    check_path(path)?;
    match metadata(path)? {
        None => Ok(None),
        Some(stat) if stat.is_file() => {
            let share = if exclusive { 0 } else { 1 };
            let input = OpenOptions::new().read(true).share_mode(share).open(path)?;
            Ok(Some(hash(input)?))
        }
        Some(_) => Err(invalid("El destino no es un archivo ordinario.").into()),
    }
}

pub fn small(path: &Path, limit: usize) -> Result<Vec<u8>> {
    let mut data = Vec::new();
    File::open(path)?
        .take(limit as u64 + 1)
        .read_to_end(&mut data)?;
    if data.len() > limit {
        return Err(invalid("El archivo supera el límite de tamaño.").into());
    }
    Ok(data)
}

pub fn plain_file(root: &Path, name: &str) -> Result<bool> {
    Ok(under(root, name)?.is_file())
}
