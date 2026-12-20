use ac_pure_setup_rust::{
    Result, archive,
    config::{self, Ini, Profile},
    files::relative,
    steam::{Installation, locate},
    transaction::{self, Transactions},
};
use std::fs::{self, File};
use std::io::Write;
use std::path::{Path, PathBuf};
use tempfile::TempDir;
use zip::write::SimpleFileOptions;

struct Fixture {
    temp: TempDir,
    ac: Installation,
}
impl Fixture {
    fn new() -> Result<Self> {
        let temp = tempfile::tempdir()?;
        let ac = Installation {
            game: temp.path().join("game"),
            config: temp.path().join("cfg"),
        };
        put(&ac.game, "acs.exe", b"fixture")?;
        Ok(Self { temp, ac })
    }

    fn service(&self) -> Transactions {
        Transactions::new(self.temp.path().join("respaldos"))
    }
}

fn put(base: &Path, file: &str, bytes: &[u8]) -> Result<()> {
    let path = base.join(file);
    fs::create_dir_all(path.parent().unwrap())?;
    fs::write(path, bytes)?;
    Ok(())
}

fn sample_profile() -> Profile {
    Profile {
        schema: 1,
        visual: [("Calidad de postprocesado".to_owned(), 3.0)].into(),
        ..Profile::default()
    }
}

#[test]
fn steam_original_en_biblioteca_alternativa() -> Result<()> {
    let temp = tempfile::tempdir()?;
    let steam = temp.path().join("steam");
    let library = temp.path().join("secondary");
    let game = library.join("steamapps/common/assettocorsa");
    let vdf = format!(
        r#""libraryfolders" {{ "1" {{ "path" "{}" }} }}"#,
        library.display().to_string().replace('\\', "\\\\")
    );
    put(&steam, "steamapps/libraryfolders.vdf", vdf.as_bytes())?;
    put(
        &library,
        "steamapps/appmanifest_244210.acf",
        br#""AppState" {"appid" "244210" "installdir" "assettocorsa"}"#,
    )?;
    put(&game, "acs.exe", b"fixture")?;
    assert_eq!(locate(std::slice::from_ref(&steam)), vec![game]);
    put(
        &library,
        "steamapps/appmanifest_244210.acf",
        br#""AppState" {"appid" "805550" "installdir" "assettocorsa"}"#,
    )?;
    assert!(locate(&[steam]).is_empty());
    Ok(())
}

#[test]
fn perfil_de_bruno_interoperable_y_falla_para_json_ambiguo() -> Result<()> {
    let profile = Profile::bruno()?;
    assert_eq!(profile.style.as_deref(), Some("Gamma"));
    assert_eq!(profile.filter.as_deref(), Some("Realism Ultra"));
    assert_eq!(Profile::parse(&profile.json()?)?.visual.len(), 30);
    let mut json = serde_json::to_string(&profile)?;
    json = json.replace(
        "\"Postprocesado\":1.0",
        "\"Postprocesado\":0,\"Postprocesado\":1",
    );
    assert!(Profile::parse(json.as_bytes()).is_err());
    Ok(())
}

#[test]
fn ini_preserva_comentarios_y_considera_ambiguos_los_duplicados() -> Result<()> {
    let mut ini =
        Ini::parse(b"\xEF\xBB\xBF[POST_PROCESS]\r\n  QUALITY = 1 ; conservar\r\nOTHER=2\r\n")?;
    assert!(ini.write("POST_PROCESS", "QUALITY", "3", false));
    assert_eq!(
        ini.bytes(),
        b"\xEF\xBB\xBF[POST_PROCESS]\r\n  QUALITY = 3 ; conservar\r\nOTHER=2\r\n"
    );
    let mut ambiguous = Ini::parse(b"[A]\nB=1\nB=2\n")?;
    assert!(!ambiguous.write("A", "B", "0", false));
    assert_eq!(ambiguous.get("A", "B"), None);
    Ok(())
}

#[test]
fn diagnosticar_no_crea_cfg_y_preserva_filtro_privado_en_exportacion() -> Result<()> {
    let fixture = Fixture::new()?;
    let state = config::inspect(&fixture.ac)?;
    assert!(!state.csp_clues && !fixture.ac.config.exists());
    put(
        &fixture.ac.config,
        "video.ini",
        b"[POST_PROCESS]\nFILTER=Filtro privado\nQUALITY=1",
    )?;
    put(
        &fixture.ac.game,
        "system/cfg/ppfilters/Filtro privado.ini",
        b"fixture",
    )?;
    let state = config::inspect(&fixture.ac)?;
    assert_eq!(state.local_filter.as_deref(), Some("Filtro privado"));
    let report = String::from_utf8(state.report("dato privado")?)?;
    assert!(!report.contains("Filtro privado"));
    assert!(!report.contains("dato privado"));
    assert!(!report.contains("gameRoot"));
    Ok(())
}

#[test]
fn rutas_windows_y_zip_inseguro_rechazados() -> Result<()> {
    for path in [
        "../outside",
        "/absoluto",
        "D:/otro",
        "extension/file.ini:stream",
        "extension/AUX.ini",
        "dir./file",
        "x\\y",
    ] {
        assert!(relative(path).is_err(), "{path}");
    }
    let fixture = Fixture::new()?;
    let path = fixture.temp.path().join("paquete.zip");
    let mut zip = zip::ZipWriter::new(File::create(&path)?);
    zip.start_file(
        "extension/config/weather_fx.ini",
        SimpleFileOptions::default(),
    )?;
    zip.write_all(b"fixture")?;
    zip.start_file("extension/CONFIG/extra.ini", SimpleFileOptions::default())?;
    zip.write_all(b"fixture")?;
    zip.finish()?;
    assert!(archive::review_zip(&path).is_err());
    assert!(archive::prepare_csp(fixture.ac, &path).is_err());
    assert!(!fixture.temp.path().join("game/dwrite.dll").exists());
    Ok(())
}

#[test]
fn montaje_windows_rechazado_al_escribir() -> Result<()> {
    let fixture = Fixture::new()?;
    let other = fixture.temp.path().join("fuera");
    fs::create_dir(&other)?;
    let link = fixture.ac.game.join("extension");
    let status = std::process::Command::new("cmd.exe")
        .args(["/d", "/c", "mklink", "/J"])
        .arg(&link)
        .arg(&other)
        .status()?;
    assert!(status.success());
    assert!(ac_pure_setup_rust::files::under(&fixture.ac.game, "extension/test.ini").is_err());
    fs::remove_dir(&link)?;
    assert!(!other.join("test.ini").exists());
    Ok(())
}

#[test]
fn aplicar_repetir_y_restaurar_sin_sobrescribir_ediciones() -> Result<()> {
    let fixture = Fixture::new()?;
    let original = b"[POST_PROCESS]\r\nQUALITY=1 ; comentario\r\n";
    let config = fixture.ac.config.join("video.ini");
    put(&fixture.ac.config, "video.ini", original)?;
    let profile = sample_profile();
    let service = fixture.service();
    let plan = transaction::compare(fixture.ac.clone(), &profile)?;
    assert_eq!(plan.changes.len(), 1);
    let point = service.apply_with(plan, || Ok(()), |_| Ok(()))?.unwrap();
    let applied = fs::read(&config)?;
    assert!(
        transaction::compare(fixture.ac.clone(), &profile)?
            .changes
            .is_empty()
    );
    fs::write(&config, b"[POST_PROCESS]\r\nQUALITY=5")?;
    let (restored, conflict) = service.restore_checked(&fixture.ac, &point)?;
    assert_eq!((restored, conflict.len()), (0, 1));
    assert_eq!(fs::read(&config)?, b"[POST_PROCESS]\r\nQUALITY=5");
    fs::write(&config, applied)?;
    assert_eq!(service.restore_checked(&fixture.ac, &point)?.0, 1);
    assert_eq!(fs::read(config)?, original);
    Ok(())
}

#[test]
fn archivo_bloqueado_y_proceso_abierto_detienen_aplicacion() -> Result<()> {
    use std::os::windows::fs::OpenOptionsExt;
    let fixture = Fixture::new()?;
    let original = b"[POST_PROCESS]\nQUALITY=1";
    put(&fixture.ac.config, "video.ini", original)?;
    let plan = transaction::compare(fixture.ac.clone(), &sample_profile())?;
    let error = || Err(std::io::Error::other("Juego abierto").into());
    assert!(
        fixture
            .service()
            .apply_with(plan, error, |_| Ok(()))
            .is_err()
    );
    let plan = transaction::compare(fixture.ac.clone(), &sample_profile())?;
    let path = fixture.ac.config.join("video.ini");
    let blocked = fs::OpenOptions::new()
        .read(true)
        .share_mode(0)
        .open(&path)?;
    assert!(
        fixture
            .service()
            .apply_with(plan, || Ok(()), |_| Ok(()))
            .is_err()
    );
    drop(blocked);
    assert_eq!(fs::read(path)?, original);
    assert!(fixture.service().available(&fixture.ac)?.is_empty());
    Ok(())
}

#[test]
#[ignore = "requiere ACPURE_TEST_CSP_ZIP con el ZIP oficial"]
fn csp_oficial_aplicar_revertir_y_proteger_csp_existente() -> Result<()> {
    let fixture = Fixture::new()?;
    let path = PathBuf::from(std::env::var_os("ACPURE_TEST_CSP_ZIP").expect("ACPURE_TEST_CSP_ZIP"));
    let plan = archive::prepare_csp(fixture.ac.clone(), &path)?;
    assert_eq!(plan.changes.len(), 696);
    let service = fixture.service();
    let point = service.apply_with(plan, || Ok(()), |_| Ok(()))?.unwrap();
    let state = config::inspect(&fixture.ac)?;
    assert_eq!(state.profile.csp.as_deref(), Some("0.2.11"));
    assert_eq!(state.profile.style.as_deref(), Some("Estándar"));
    assert_eq!(state.profile.weather_fx, Some(true));
    assert!(archive::prepare_csp(fixture.ac.clone(), &path).is_err());
    assert_eq!(service.restore_checked(&fixture.ac, &point)?.0, 696);
    let plan = archive::prepare_csp(fixture.ac.clone(), &path)?;
    let error = service.apply_with(
        plan,
        || Ok(()),
        |index| {
            if index == 5 {
                Err(std::io::Error::other("Fallo simulado entre archivos").into())
            } else {
                Ok(())
            }
        },
    );
    assert!(error.unwrap_err().to_string().contains("Se revirtieron"));
    assert!(!fixture.ac.game.join("dwrite.dll").exists());
    assert!(service.available(&fixture.ac)?.is_empty());
    Ok(())
}

#[test]
#[ignore = "requiere ACPURE_TEST_PURE_ZIP y ACPURE_TEST_REFERENCE_DLL"]
fn pure_real_incluye_ajustes_gamma_y_restaura_en_temporal() -> Result<()> {
    let fixture = Fixture::new()?;
    let path =
        PathBuf::from(std::env::var_os("ACPURE_TEST_PURE_ZIP").expect("ACPURE_TEST_PURE_ZIP"));
    let dll = PathBuf::from(
        std::env::var_os("ACPURE_TEST_REFERENCE_DLL").expect("ACPURE_TEST_REFERENCE_DLL"),
    );
    fs::copy(dll, fixture.ac.game.join("dwrite.dll"))?;
    put(
        &fixture.ac.game,
        config::CSP_MANIFEST,
        b"[VERSION]\nSHADERS_PATCH=0.3.0-preview675\nSHADERS_PATCH_BUILD=4210",
    )?;
    put(
        &fixture.ac.game,
        config::STOCK_WEATHER,
        b"[BASIC]\nENABLED=0\nIMPLEMENTATION=base\nCONTROLLER=base",
    )?;
    put(&fixture.ac.game, config::BASE_WEATHER, b"fixture")?;
    let plan = archive::prepare_pure(fixture.ac.clone(), &Profile::bruno()?, &path)?;
    assert_eq!(plan.changes.len(), 760);
    assert!(
        !plan
            .changes
            .iter()
            .any(|change| change.file.ends_with(".bat"))
    );
    let point = fixture
        .service()
        .apply_with(plan, || Ok(()), |_| Ok(()))?
        .unwrap();
    let state = config::inspect(&fixture.ac)?;
    assert_eq!(state.profile.gamma.as_deref(), Some("3.21"));
    assert_eq!(state.profile.lcs.as_deref(), Some("3.21"));
    assert_eq!(state.profile.style.as_deref(), Some("Gamma"));
    assert_eq!(state.profile.controller.as_deref(), Some("Pure Static"));
    assert_eq!(state.profile.weather_fx, Some(true));
    assert_eq!(
        fixture.service().restore_checked(&fixture.ac, &point)?.0,
        760
    );
    assert!(fixture.ac.game.join("dwrite.dll").exists());
    Ok(())
}

#[test]
#[ignore = "descarga el ZIP público oficial de CSP"]
fn descarga_real_y_prepara_vista_previa_sin_escribir_en_juego() -> Result<()> {
    let fixture = Fixture::new()?;
    let plan = archive::download_csp(fixture.ac.clone())?;
    assert_eq!(plan.changes.len(), 696);
    assert!(!fixture.ac.game.join("extension").exists());
    Ok(())
}
