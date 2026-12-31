#![windows_subsystem = "windows"]

mod audio;
mod desktop;
mod engine;
mod model;
mod setup;
mod store;
#[cfg(test)]
mod tests;
mod ui;

use anyhow::{Context, Result, bail};
use eframe::egui;
use std::{env, path::PathBuf};
use store::{DATABASE, Store};

fn main() {
    let command_line = env::args_os()
        .skip(1)
        .any(|a| a == "--prepare-data" || a == "--install");
    if let Err(e) = run() {
        eprintln!("{e:#}");
        if !command_line {
            rfd::MessageDialog::new()
                .set_title("Smart Pomodoro could not open")
                .set_description(format!("{e:#}"))
                .set_level(rfd::MessageLevel::Error)
                .show();
        }
        std::process::exit(1);
    }
}

fn run() -> Result<()> {
    let mut args = env::args_os().skip(1);
    let installer = args.len() == 0
        && env::current_exe()?
            .file_name()
            .is_some_and(|s| s.eq_ignore_ascii_case("SmartPomodoro_Installer.exe"));
    let mut install = installer;
    let mut launch = installer;
    let mut prepare = false;
    let mut directory = None;
    let mut legacy = None;
    while let Some(arg) = args.next() {
        match arg.to_str() {
            Some("--data-dir") => {
                directory = Some(PathBuf::from(args.next().context("Missing data folder")?))
            }
            Some("--legacy-db") => {
                legacy = Some(PathBuf::from(
                    args.next().context("Missing legacy database path")?,
                ))
            }
            Some("--prepare-data") => prepare = true,
            Some("--install") => install = true,
            Some("--launch") => launch = true,
            _ => bail!("Unknown argument {}", arg.to_string_lossy()),
        }
    }
    if let Some(path) = &legacy {
        anyhow::ensure!(path.is_file(), "The legacy database does not exist.");
    }
    if install {
        anyhow::ensure!(
            directory.is_none() && !prepare,
            "Setup uses the Windows user profile."
        );
        return setup::install(legacy.as_deref(), launch);
    }
    anyhow::ensure!(!launch, "--launch requires --install.");
    let directory = match directory {
        Some(dir) => dir,
        None => {
            let installed =
                PathBuf::from(env::var_os("LOCALAPPDATA").context("Locate your Windows profile")?)
                    .join("SmartPomodoro");
            let exe = env::current_exe()?;
            let beside = exe.parent().context("Locate the application")?;
            if beside.join(DATABASE).is_file() {
                beside.to_owned()
            } else {
                if legacy.is_none() {
                    legacy = env::current_dir()
                        .ok()
                        .map(|p| p.join(DATABASE))
                        .filter(|p| p.is_file());
                }
                installed
            }
        }
    };
    let Some(instance) = desktop::Instance::acquire(&directory, !prepare)? else {
        return Ok(());
    };
    let store = Store::open(&directory, legacy.as_deref())?;
    let core = engine::Engine::open(store)?;
    if prepare {
        return Ok(());
    }
    let rgba = image::load_from_memory_with_format(
        include_bytes!("../app_icon.ico"),
        image::ImageFormat::Ico,
    )?
    .into_rgba8();
    let icon = egui::IconData {
        width: rgba.width(),
        height: rgba.height(),
        rgba: rgba.into_raw(),
    };
    let mut viewport = egui::ViewportBuilder::default()
        .with_title("Smart Pomodoro")
        .with_icon(icon.clone())
        .with_inner_size([1130.0, 790.0])
        .with_min_inner_size([550.0, 460.0]);
    if core.prefs.on_top {
        viewport = viewport.with_always_on_top();
    }
    let options = eframe::NativeOptions {
        viewport,
        centered: true,
        ..Default::default()
    };
    eframe::run_native(
        "Smart Pomodoro",
        options,
        Box::new(move |cc| Ok(Box::new(ui::App::new(&cc.egui_ctx, core, instance, &icon)?))),
    )
    .map_err(|e| anyhow::anyhow!("Open the desktop window. {e}"))?;
    Ok(())
}
