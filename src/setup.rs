use crate::{
    desktop::{Instance, wide},
    engine::Engine,
    store::{DATABASE, Store},
};
use anyhow::{Context, Result};
use std::{
    ffi::OsString,
    fs,
    os::windows::ffi::OsStringExt,
    path::{Path, PathBuf},
    process::Command,
};
use windows::{
    Win32::{System::Com::*, UI::Shell::*},
    core::{GUID, Interface, PCWSTR},
};

fn known_folder(id: &GUID) -> Result<PathBuf> {
    unsafe {
        let path = SHGetKnownFolderPath(id, KF_FLAG_CREATE, None)?;
        let folder = PathBuf::from(OsString::from_wide(path.as_wide()));
        CoTaskMemFree(Some(path.0.cast()));
        Ok(folder)
    }
}

fn save_shortcut(path: &Path, exe: &Path, folder: &Path) -> Result<()> {
    struct Apartment;
    impl Drop for Apartment {
        fn drop(&mut self) {
            unsafe {
                CoUninitialize();
            }
        }
    }
    // Shell links use an apartment-threaded COM object; release the interfaces before uninitializing.
    unsafe {
        CoInitializeEx(None, COINIT_APARTMENTTHREADED).ok()?;
        let _apartment = Apartment;
        let shortcut: IShellLinkW = CoCreateInstance(&ShellLink, None, CLSCTX_INPROC_SERVER)?;
        let exe = wide(exe);
        shortcut.SetPath(PCWSTR(exe.as_ptr()))?;
        shortcut.SetWorkingDirectory(PCWSTR(wide(folder).as_ptr()))?;
        shortcut.SetIconLocation(PCWSTR(exe.as_ptr()), 0)?;
        shortcut.SetDescription(PCWSTR(
            wide("Smart Pomodoro focus timer and task planner").as_ptr(),
        ))?;
        let document: IPersistFile = shortcut.cast()?;
        document.Save(PCWSTR(wide(path).as_ptr()), true)?;
    }
    Ok(())
}

pub fn install_in(
    source: &Path,
    directory: &Path,
    desktop: &Path,
    legacy: Option<&Path>,
) -> Result<PathBuf> {
    let _instance = Instance::acquire(directory, false)?.context("Open the installation folder")?;
    fs::create_dir_all(desktop)?;
    let target = directory.join("SmartPomodoro.exe");
    let beside = source
        .parent()
        .context("Locate the setup executable")?
        .join(DATABASE);
    let legacy = legacy.or_else(|| beside.is_file().then_some(beside.as_path()));
    let _profile = Engine::open(Store::open(directory, legacy)?)?;
    if !target.is_file() || target.canonicalize()? != source.canonicalize()? {
        let mut staged = tempfile::Builder::new()
            .prefix("smart-pomodoro-")
            .suffix(".exe")
            .tempfile_in(directory)?;
        std::io::copy(&mut fs::File::open(source)?, staged.as_file_mut())?;
        staged.as_file().sync_all()?;
        staged
            .persist(&target)
            .context("Install the executable. Close any running Smart Pomodoro window and retry")?;
    }
    let link = desktop.join("Smart Pomodoro Tracker.lnk");
    let staged = tempfile::Builder::new()
        .prefix("Smart Pomodoro setup-")
        .suffix(".lnk")
        .tempfile_in(desktop)?
        .into_temp_path();
    save_shortcut(&staged, &target, directory).context("Create the desktop shortcut")?;
    staged.persist(&link).context("Save the desktop shortcut")?;
    println!("Installed {}", target.display());
    println!("Desktop shortcut {}", link.display());
    Ok(target)
}

pub fn install(legacy: Option<&Path>, launch: bool) -> Result<()> {
    let directory = known_folder(&FOLDERID_LocalAppData)?.join("SmartPomodoro");
    let desktop = known_folder(&FOLDERID_Desktop)?;
    let target = install_in(&std::env::current_exe()?, &directory, &desktop, legacy)?;
    if launch {
        Command::new(target)
            .current_dir(directory)
            .spawn()
            .context("Open Smart Pomodoro")?;
    }
    Ok(())
}
