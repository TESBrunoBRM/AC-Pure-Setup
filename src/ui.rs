use ac_pure_setup_rust::{
    Result, archive,
    config::{self, Diagnosis, Profile},
    steam::{self, Installation},
    transaction::{self, Plan, RestorePoint, Transactions},
};
use eframe::egui::{self, Color32, RichText, Ui};
use std::path::PathBuf;
use std::sync::mpsc::{self, Receiver, TryRecvError};

const INK: Color32 = Color32::from_rgb(18, 35, 49);
const MUTED: Color32 = Color32::from_rgb(66, 85, 98);
const ACCENT: Color32 = Color32::from_rgb(0, 90, 81);
const SURFACE: Color32 = Color32::from_rgb(232, 243, 242);
const BACKGROUND: Color32 = Color32::from_rgb(248, 250, 251);
const APP_TITLE: &str = "AC Pure Setup · Rust";

enum Tab {
    Diagnose,
    Bruno,
    Packages,
    Restore,
    Guide,
}
enum Outcome {
    Roots(Vec<PathBuf>),
    Scan(Installation, Diagnosis),
    ScanWithNotice(Installation, Diagnosis, String),
    Ready(Plan),
    Backups(Vec<RestorePoint>),
    Restore(Installation, RestorePoint, Vec<(String, String)>),
    Changed(Installation, String),
    Text(String),
}
enum Pending {
    Apply(Plan),
    Restore(Installation, RestorePoint, Vec<(String, String)>),
}

pub struct Setup {
    tab: Tab,
    roots: Vec<PathBuf>,
    installation: Option<Installation>,
    diagnosis: Option<Diagnosis>,
    worker: Option<Receiver<Result<Outcome>>>,
    busy: bool,
    notice: String,
    bad: bool,
    in_game: &'static str,
    pending: Option<Pending>,
    backups: Vec<RestorePoint>,
}

impl Setup {
    pub fn new(context: &eframe::CreationContext<'_>) -> Self {
        let mut visuals = egui::Visuals::light();
        visuals.override_text_color = Some(INK);
        visuals.selection.bg_fill = SURFACE;
        context.egui_ctx.set_theme(egui::Theme::Light);
        context.egui_ctx.set_visuals_of(egui::Theme::Light, visuals);
        let mut style = (*context.egui_ctx.style_of(egui::Theme::Light)).clone();
        style.spacing.item_spacing = egui::vec2(10.0, 10.0);
        style.spacing.button_padding = egui::vec2(12.0, 8.0);
        context.egui_ctx.set_style_of(egui::Theme::Light, style);
        let mut app = Self {
            tab: Tab::Diagnose,
            roots: vec![],
            installation: None,
            diagnosis: None,
            worker: None,
            busy: false,
            notice: String::new(),
            bad: false,
            in_game: "Pendiente",
            pending: None,
            backups: vec![],
        };
        app.run(
            &context.egui_ctx,
            "Buscando el juego en las bibliotecas de Steam…",
            || Ok(Outcome::Roots(steam::find_steam())),
        );
        app
    }

    fn run(
        &mut self,
        ctx: &egui::Context,
        message: &str,
        work: impl FnOnce() -> Result<Outcome> + Send + 'static,
    ) {
        if self.busy {
            return;
        }
        let (tx, rx) = mpsc::channel();
        self.worker = Some(rx);
        self.notice = message.to_owned();
        self.bad = false;
        self.busy = true;
        let ctx = ctx.clone();
        std::thread::spawn(move || {
            let _ = tx.send(work());
            ctx.request_repaint();
        });
    }

    fn scan(&mut self, ctx: &egui::Context, root: PathBuf) {
        self.run(
            ctx,
            "Leyendo la instalación sin modificarla…",
            move || {
                let ac = Installation::windows(root)?;
                let state = config::inspect(&ac)?;
                Ok(Outcome::Scan(ac, state))
            },
        );
    }

    fn event(&mut self, ctx: &egui::Context) {
        let Some(receiver) = &self.worker else {
            return;
        };
        let result = match receiver.try_recv() {
            Err(TryRecvError::Empty) => return,
            Err(TryRecvError::Disconnected) => {
                Err(std::io::Error::other("Windows interrumpió la operación.").into())
            }
            Ok(result) => result,
        };
        self.worker = None;
        self.busy = false;
        match result {
            Ok(Outcome::Roots(roots)) => {
                self.roots = roots;
                if self.roots.len() == 1 {
                    self.scan(ctx, self.roots[0].clone());
                } else {
                    self.notice = "Selecciona la carpeta de Assetto Corsa.".into();
                }
            }
            Ok(Outcome::Scan(ac, state)) => {
                self.installation = Some(ac);
                self.diagnosis = Some(state);
                self.backups.clear();
                self.in_game = "Pendiente";
                self.notice = "Diagnóstico de solo lectura completado.".into();
            }
            Ok(Outcome::ScanWithNotice(ac, state, notice)) => {
                self.installation = Some(ac);
                self.diagnosis = Some(state);
                self.notice = notice;
            }
            Ok(Outcome::Ready(plan)) => {
                self.notice = if plan.changes.is_empty() {
                    "La comparación no produjo cambios de archivos."
                } else {
                    "Revisa los destinos antes de aplicar."
                }
                .into();
                self.pending = Some(Pending::Apply(plan));
            }
            Ok(Outcome::Backups(backups)) => {
                self.notice = format!("Respaldos visibles: {}", backups.len());
                self.backups = backups;
            }
            Ok(Outcome::Restore(ac, point, rows)) => {
                self.notice = "Revisa qué archivos se restaurarán o conservarán.".into();
                self.pending = Some(Pending::Restore(ac, point, rows));
            }
            Ok(Outcome::Changed(ac, message)) => {
                self.in_game = "Pendiente";
                self.backups.clear();
                self.run(ctx, "Actualizando el diagnóstico…", move || {
                    let state = config::inspect(&ac)?;
                    Ok(Outcome::ScanWithNotice(ac, state, message))
                });
            }
            Ok(Outcome::Text(message)) => {
                self.notice = message;
            }
            Err(error) => {
                self.notice = error.to_string();
                self.bad = true;
            }
        }
    }

    fn selected(&mut self) -> Option<Installation> {
        if self.installation.is_none() {
            self.notice = "Selecciona primero la instalación del juego en Diagnóstico.".into();
            self.bad = true;
        }
        self.installation.clone()
    }

    fn heading(ui: &mut Ui, title: &str, detail: &str) {
        ui.label(RichText::new(title).size(25.0).strong());
        ui.label(RichText::new(detail).color(MUTED));
        ui.add_space(8.0);
    }

    fn primary(ui: &mut Ui, text: &str) -> egui::Response {
        ui.add(egui::Button::new(RichText::new(text).color(Color32::WHITE).strong()).fill(ACCENT))
    }

    fn diagnose(&mut self, ui: &mut Ui) {
        Self::heading(
            ui,
            "Diagnóstico",
            "Comprueba la instalación y sus ajustes sin cambiar el juego.",
        );
        if let Some(ac) = &self.installation {
            ui.label(RichText::new(ac.game.display().to_string()).monospace());
        }
        let mut scan = None;
        for root in &self.roots {
            if self
                .installation
                .as_ref()
                .is_some_and(|ac| ac.game == *root)
            {
                continue;
            }
            if ui.button(format!("Usar {}", root.display())).clicked() {
                scan = Some(root.clone());
            }
        }
        ui.horizontal_wrapped(|ui| {
            if Self::primary(ui, "Diagnosticar").clicked() {
                if let Some(ac) = &self.installation {
                    scan = Some(ac.game.clone());
                } else {
                    self.run(ui.ctx(), "Buscando Steam…", || {
                        Ok(Outcome::Roots(steam::find_steam()))
                    });
                }
            }
            if ui.button("Elegir carpeta…").clicked()
                && let Some(path) = rfd::FileDialog::new()
                    .set_title("Selecciona la carpeta que contiene acs.exe")
                    .pick_folder()
            {
                scan = Some(path);
            }
            if ui.button("Exportar diagnóstico…").clicked() {
                let data = self
                    .diagnosis
                    .as_ref()
                    .map(|state| state.report(self.in_game));
                if let Some(data) = data {
                    self.save(ui, "AC-Pure-diagnostico.json", data);
                } else {
                    self.notice = "Primero ejecuta el diagnóstico.".into();
                }
            }
        });
        if let Some(path) = scan {
            self.scan(ui.ctx(), path);
        }
        let Some(state) = &self.diagnosis else {
            return;
        };
        let p = &state.profile;
        let unknown = |value: Option<&str>, evidence| {
            value.map(str::to_owned).unwrap_or_else(|| {
                if evidence {
                    "Versión sin confirmar".into()
                } else {
                    "Sin señales".into()
                }
            })
        };
        ui.separator();
        egui::Grid::new("diagnosis-grid")
            .num_columns(2)
            .striped(true)
            .spacing([24.0, 8.0])
            .show(ui, |ui| {
                for (label, value) in [
                    (
                        "Custom Shaders Patch",
                        p.csp
                            .as_ref()
                            .map(|version| {
                                format!(
                                    "{version} · compilación {}",
                                    p.csp_build.unwrap_or_default()
                                )
                            })
                            .unwrap_or_else(|| unknown(None, state.csp_clues)),
                    ),
                    ("Pure Gamma", unknown(p.gamma.as_deref(), state.gamma_files)),
                    ("Pure LCS", unknown(p.lcs.as_deref(), state.lcs_files)),
                    (
                        "Weather FX",
                        format!(
                            "{} · {}",
                            match p.weather_fx {
                                Some(true) => "Activo",
                                Some(false) => "Desactivado",
                                None => "Sin confirmar",
                            },
                            p.style.as_deref().unwrap_or("estilo sin confirmar")
                        ),
                    ),
                    (
                        "Controlador",
                        p.controller.as_deref().unwrap_or("Sin confirmar").into(),
                    ),
                    (
                        "Solar/Sol",
                        unknown(state.sol_version.as_deref(), state.sol_files),
                    ),
                    (
                        "Filtro PP",
                        state
                            .local_filter
                            .as_deref()
                            .unwrap_or("Sin confirmar")
                            .into(),
                    ),
                    ("Prueba dentro del juego", self.in_game.into()),
                ] {
                    ui.strong(label);
                    ui.label(value);
                    ui.end_row();
                }
            });
        ui.collapsing("Ajustes visuales detectados", |ui| {
            for (key, value) in &p.visual {
                ui.label(format!("{key}: {value}"));
            }
        });
    }

    fn bruno(&mut self, ui: &mut Ui) {
        Self::heading(
            ui,
            "Config de BRUNO",
            "Pure 3.21 Gamma · CSP Preview 675 · Realism Ultra",
        );
        ui.label("El perfil viene dentro del EXE. La instalación puede usar tu ZIP oficial de Pure guardado junto al programa, en Paquetes o en Descargas.");
        ui.horizontal_wrapped(|ui| {
            if Self::primary(ui, "Cargar/instalar config de BRUNO").clicked()
                && let Some(ac) = self.selected()
            {
                self.run(
                    ui.ctx(),
                    "Preparando el perfil y comprobando los paquetes locales…",
                    move || {
                        let profile = Profile::bruno()?;
                        let state = config::inspect(&ac)?;
                        if state.allows_pure()
                            && let Some(zip) = archive::locate_pure()
                        {
                            return Ok(Outcome::Ready(archive::prepare_pure(ac, &profile, &zip)?));
                        }
                        Ok(Outcome::Ready(transaction::compare(ac, &profile)?))
                    },
                );
            }
            if ui.button("Descargar config de BRUNO").clicked() {
                self.save(
                    ui,
                    "Config-de-BRUNO.json",
                    Profile::bruno().and_then(|p| p.json()),
                );
            }
        });
        ui.separator();
        if ui.button("Comparar otro perfil JSON…").clicked()
            && let Some(ac) = self.selected()
            && let Some(path) = rfd::FileDialog::new()
                .add_filter("Perfil JSON", &["json"])
                .pick_file()
        {
            self.run(
                ui.ctx(),
                "Comparando los ajustes compatibles…",
                move || {
                    Ok(Outcome::Ready(transaction::compare(
                        ac,
                        &Profile::load(&path)?,
                    )?))
                },
            );
        }
        if ui.button("Exportar mi perfil detectado…").clicked() {
            if let Some(diagnosis) = &self.diagnosis {
                self.save(ui, "AC-Pure-perfil.json", diagnosis.profile.json());
            } else {
                self.notice = "Primero ejecuta el diagnóstico.".into();
            }
        }
    }

    fn packages(&mut self, ui: &mut Ui) {
        Self::heading(
            ui,
            "Paquetes",
            "La app prepara cada archivo en una carpeta temporal antes de pedir confirmación.",
        );
        ui.strong("CSP público 0.2.11");
        ui.label("Alternativa gratuita con clima estándar. Si ya existe CSP, Pure o Sol, la app conserva esa instalación.");
        ui.horizontal_wrapped(|ui| {
            if Self::primary(ui, "Descargar y preparar CSP").clicked()
                && let Some(ac) = self.selected()
            {
                self.run(
                    ui.ctx(),
                    "Descargando de AC Stuff y verificando el ZIP…",
                    move || Ok(Outcome::Ready(archive::download_csp(ac)?)),
                );
            }
            if ui.button("Usar ZIP oficial de CSP…").clicked()
                && let Some(ac) = self.selected()
                && let Some(path) = choose_zip()
            {
                self.run(
                    ui.ctx(),
                    "Comprobando y preparando el ZIP de CSP…",
                    move || Ok(Outcome::Ready(archive::prepare_csp(ac, &path)?)),
                );
            }
        });
        ui.separator();
        ui.strong("Pure 3.21 Highres");
        ui.label("Para instalarlo se requiere el ZIP del autor y el CSP Preview 675 de referencia con Weather FX. Las otras combinaciones se revisan en la guía.");
        ui.horizontal_wrapped(|ui| {
            if ui.button("Usar mi ZIP de Pure para BRUNO…").clicked()
                && let Some(ac) = self.selected()
                && let Some(path) = choose_zip()
            {
                self.run(
                    ui.ctx(),
                    "Validando Pure y preparando los archivos locales…",
                    move || {
                        Ok(Outcome::Ready(archive::prepare_pure(
                            ac,
                            &Profile::bruno()?,
                            &path,
                        )?))
                    },
                );
            }
            if ui.button("Revisar un ZIP sin instalar…").clicked()
                && let Some(path) = choose_zip()
            {
                self.run(
                    ui.ctx(),
                    "Revisando la estructura del paquete…",
                    move || Ok(Outcome::Text(archive::review_zip(&path)?)),
                );
            }
        });
    }

    fn backup(&mut self, ui: &mut Ui) {
        Self::heading(
            ui,
            "Restaurar",
            "Los respaldos de esta edición cubren los archivos tocados por Rust. Los cambios posteriores se conservan.",
        );
        if Self::primary(ui, "Buscar respaldos").clicked()
            && let Some(ac) = self.selected()
        {
            self.run(ui.ctx(), "Buscando respaldos…", move || {
                Ok(Outcome::Backups(Transactions::windows()?.available(&ac)?))
            });
        }
        let mut wanted = None;
        for point in &self.backups {
            if ui
                .button(format!("{} · {} archivos", point.title, point.count))
                .clicked()
            {
                wanted = Some(point.clone());
            }
        }
        if let Some(point) = wanted
            && let Some(ac) = self.selected()
        {
            self.run(ui.ctx(), "Revisando cambios posteriores…", move || {
                let rows = Transactions::windows()?.preview(&ac, &point)?;
                Ok(Outcome::Restore(ac, point, rows))
            });
        }
    }

    fn guide(&mut self, ui: &mut Ui) {
        Self::heading(
            ui,
            "Guía y prueba",
            "Comprueba el resultado dentro de Assetto Corsa después de instalar.",
        );
        ui.label("Gamma requiere CSP con Weather FX. La opción automática de este proyecto comprueba la edición Highres con CSP Preview 675 de referencia.");
        ui.label("Para LCS, la nota de Pure 3.21 indica CSP 0.3.302 o posterior para el postprocesado revisado. Rain FX y HDR dependen de la versión y del filtro.");
        ui.label("En Content Manager: Settings → Custom Shaders Patch → Weather FX → Active → Weather Style: Pure Gamma o Pure LCS. En Drive, elige Pure como Weather controller.");
        ui.hyperlink_to(
            "Publicación oficial de Pure 3.21",
            "https://www.patreon.com/posts/pure-3-21-153097210",
        );
        ui.hyperlink_to(
            "Vídeo de instalación de Peter Boese",
            "https://vimeo.com/1059224326/48e6cf0dce",
        );
        ui.hyperlink_to("CSP oficial en AC Stuff", "https://acstuff.club/patch/");
        ui.separator();
        ui.label("Abre una práctica offline en Monza con un coche base. En pista, abre Pure Planner y cambia de cielo claro a cubierto. Comprueba que se aplica y registra el resultado del diagnóstico.");
        ui.horizontal_wrapped(|ui| {
            if ui.button("Vi cargar el clima de Pure").clicked() {
                if self.diagnosis.as_ref().is_some_and(|d| {
                    d.profile.weather_fx == Some(true)
                        && matches!(d.profile.style.as_deref(), Some("Gamma" | "LCS"))
                }) {
                    self.in_game = "Confirmado por el usuario";
                    self.notice = "Confirmación del usuario registrada.".into();
                } else {
                    self.notice = "Selecciona Pure en Weather FX y vuelve a diagnosticar.".into();
                }
            }
            if ui.button("Falló la prueba").clicked() && self.diagnosis.is_some() {
                self.in_game = "El usuario informó un fallo";
                self.notice = "Fallo de la prueba registrado.".into();
            }
        });
    }

    fn save(&mut self, ui: &Ui, name: &str, data: Result<Vec<u8>>) {
        let data = match data {
            Ok(data) => data,
            Err(e) => {
                self.notice = e.to_string();
                self.bad = true;
                return;
            }
        };
        if let Some(path) = rfd::FileDialog::new()
            .set_file_name(name)
            .add_filter("Archivo JSON", &["json"])
            .save_file()
        {
            self.run(ui.ctx(), "Guardando JSON local…", move || {
                std::fs::write(path, data)?;
                Ok(Outcome::Text("Archivo JSON guardado.".into()))
            });
        }
    }

    fn confirmation(&mut self, ctx: &egui::Context) {
        let Some(item) = &self.pending else {
            return;
        };
        let mut open = true;
        let mut apply = false;
        let mut cancel = false;
        let title = match item {
            Pending::Apply(plan) => plan.title.as_str(),
            Pending::Restore(..) => "Revisar restauración",
        };
        egui::Window::new(title)
            .open(&mut open)
            .collapsible(false)
            .default_width(700.0)
            .show(ctx, |ui| {
                let (notes, rows): (&[String], Vec<(&str, &str)>) = match item {
                    Pending::Apply(plan) => (
                        &plan.notes,
                        plan.changes
                            .iter()
                            .map(|change| {
                                (
                                    change.file.as_str(),
                                    match (change.scope, change.before.is_some()) {
                                        (transaction::Scope::Game, _) => "Crear · juego",
                                        (transaction::Scope::Config, true) => {
                                            "Reemplazar · configuración"
                                        }
                                        _ => "Crear · configuración",
                                    },
                                )
                            })
                            .collect(),
                    ),
                    Pending::Restore(_, _, rows) => (
                        &[],
                        rows.iter()
                            .map(|(key, state)| (key.as_str(), state.as_str()))
                            .collect(),
                    ),
                };
                egui::ScrollArea::vertical()
                    .id_salt("plan-notes")
                    .max_height(155.0)
                    .show(ui, |ui| {
                        for note in notes {
                            ui.label(note);
                        }
                    });
                ui.separator();
                ui.strong(format!("{} archivos", rows.len()));
                egui::ScrollArea::vertical()
                    .id_salt("plan-files")
                    .max_height(240.0)
                    .show_rows(ui, 26.0, rows.len(), |ui, range| {
                        for index in range {
                            ui.horizontal(|ui| {
                                ui.label(rows[index].1);
                                ui.monospace(rows[index].0);
                            });
                        }
                    });
                ui.horizontal(|ui| {
                    if !rows.is_empty() && Self::primary(ui, "Confirmar cambios").clicked() {
                        apply = true;
                    }
                    if ui
                        .button(if rows.is_empty() {
                            "Cerrar"
                        } else {
                            "Cancelar"
                        })
                        .clicked()
                    {
                        cancel = true;
                    }
                });
            });
        if apply {
            if let Some(pending) = self.pending.take() {
                match pending {
                    Pending::Apply(plan) => {
                        self.run(ctx, "Preparando respaldos y aplicando archivos…", move || {
                            let ac = plan.ac.clone();
                            let count = plan.changes.len();
                            Transactions::windows()?.apply(plan)?;
                            Ok(Outcome::Changed(ac, format!("{count} archivos aplicados. Comprueba el resultado en pista.")))
                        });
                    }
                    Pending::Restore(ac, point, _) => {
                        self.run(ctx, "Restaurando los archivos revisados…", move || {
                            let (count, conflicts) =
                                Transactions::windows()?.restore(&ac, &point)?;
                            let detail = if conflicts.is_empty() {
                                String::new()
                            } else {
                                format!(" {}", conflicts.join(", "))
                            };
                            Ok(Outcome::Changed(
                                ac,
                                format!(
                                    "Restaurados: {count}. Conservados: {}.{detail}",
                                    conflicts.len()
                                ),
                            ))
                        })
                    }
                }
            }
        } else if cancel || !open {
            self.pending = None;
        }
    }
}

fn choose_zip() -> Option<PathBuf> {
    rfd::FileDialog::new()
        .set_title("Selecciona un ZIP oficial autorizado")
        .add_filter("ZIP", &["zip"])
        .pick_file()
}

impl eframe::App for Setup {
    fn clear_color(&self, _visuals: &egui::Visuals) -> [f32; 4] {
        BACKGROUND.to_normalized_gamma_f32()
    }

    fn ui(&mut self, ui: &mut Ui, _frame: &mut eframe::Frame) {
        let ctx = ui.ctx().clone();
        self.event(&ctx);
        // Ensure readable contrast regardless of the renderer clear color.
        ui.painter().rect_filled(ui.max_rect(), 0.0, BACKGROUND);
        egui::Frame::new()
            .fill(SURFACE)
            .inner_margin(egui::Margin::symmetric(24, 15))
            .show(ui, |ui| {
                ui.set_width(ui.available_width());
                ui.label(RichText::new(APP_TITLE).size(31.0).strong().color(INK));
                ui.label(
                    RichText::new("Assetto Corsa de Steam · Windows x64")
                        .color(MUTED)
                        .size(15.0),
                );
            });
        ui.add_enabled_ui(!self.busy && self.pending.is_none(), |ui| {
            ui.horizontal_wrapped(|ui| {
                for (name, tab) in [
                    ("Diagnóstico", Tab::Diagnose),
                    ("Config de BRUNO", Tab::Bruno),
                    ("Paquetes", Tab::Packages),
                    ("Restaurar", Tab::Restore),
                    ("Guía y prueba", Tab::Guide),
                ] {
                    let selected =
                        std::mem::discriminant(&self.tab) == std::mem::discriminant(&tab);
                    if ui.selectable_label(selected, name).clicked() {
                        self.tab = tab;
                    }
                }
            });
            ui.separator();
            egui::ScrollArea::vertical()
                .auto_shrink([false, false])
                .max_height((ui.available_height() - 85.0).max(100.0))
                .show(ui, |ui| {
                    egui::Frame::new()
                        .inner_margin(egui::Margin::symmetric(16, 8))
                        .show(ui, |ui| match self.tab {
                            Tab::Diagnose => self.diagnose(ui),
                            Tab::Bruno => self.bruno(ui),
                            Tab::Packages => self.packages(ui),
                            Tab::Restore => self.backup(ui),
                            Tab::Guide => self.guide(ui),
                        });
                });
        });
        ui.separator();
        ui.horizontal(|ui| {
            if self.busy {
                ui.spinner();
            }
            ui.label(RichText::new(&self.notice).color(if self.bad {
                Color32::from_rgb(145, 31, 35)
            } else {
                MUTED
            }));
        });
        self.confirmation(&ctx);
    }
}
