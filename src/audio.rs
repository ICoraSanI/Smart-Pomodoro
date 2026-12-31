use crate::{desktop::wide, model::Prefs};
use anyhow::{Result, ensure};
use std::ptr::{null, null_mut};
use windows_sys::Win32::Media::{Audio::*, Multimedia::mciSendStringW};

fn memory(bytes: &'static [u8], flags: u32) -> bool {
    unsafe {
        PlaySoundW(
            bytes.as_ptr().cast(),
            null_mut(),
            SND_MEMORY | SND_ASYNC | flags,
        ) != 0
    }
}

pub fn rain(on: bool) {
    if on {
        memory(
            include_bytes!(concat!(env!("OUT_DIR"), "/rain.wav")),
            SND_LOOP,
        );
    } else {
        unsafe {
            PlaySoundW(null(), null_mut(), 0);
        }
    }
}

pub fn alarm(prefs: &Prefs) -> Result<()> {
    match prefs.tone.as_str() {
        "Custom Audio" => {
            ensure!(
                std::path::Path::new(&prefs.audio_file).is_file()
                    && !prefs.audio_file.contains('"'),
                "Choose an existing WAV or MP3 file."
            );
            let command =
                |s: &str| unsafe { mciSendStringW(wide(s).as_ptr(), null_mut(), 0, null_mut()) };
            command("close smart_pomodoro_alarm");
            ensure!(
                command(&format!(
                    "open \"{}\" alias smart_pomodoro_alarm",
                    prefs.audio_file
                )) == 0
                    && command("play smart_pomodoro_alarm from 0") == 0,
                "Windows could not play the selected audio file."
            );
        }
        "Christmas Bells" => {
            ensure!(
                memory(include_bytes!(concat!(env!("OUT_DIR"), "/bells.wav")), 0),
                "The audio device could not play the bells."
            );
        }
        _ => {
            ensure!(
                unsafe {
                    PlaySoundW(
                        wide("SystemAsterisk").as_ptr(),
                        null_mut(),
                        SND_ALIAS | SND_ASYNC,
                    ) != 0
                },
                "The system chime is unavailable."
            );
        }
    }
    Ok(())
}
