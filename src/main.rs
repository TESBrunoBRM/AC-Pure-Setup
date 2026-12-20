#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod ui;

fn main() -> eframe::Result {
    eframe::run_native(
        "AC Pure Setup · Rust",
        eframe::NativeOptions {
            viewport: eframe::egui::ViewportBuilder::default()
                .with_inner_size([970.0, 730.0])
                .with_min_inner_size([720.0, 530.0]),
            ..Default::default()
        },
        Box::new(|setup| Ok(Box::new(ui::Setup::new(setup)))),
    )
}
