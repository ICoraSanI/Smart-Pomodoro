fn main() {
    let output = std::path::PathBuf::from(std::env::var_os("OUT_DIR").unwrap());
    let mut noise = 17u32;
    let mut last = 0.0;
    write_wav(&output.join("rain.wav"), 8 * 22050, |i| {
        noise = noise.wrapping_mul(1664525).wrapping_add(1013904223);
        last = (last + 0.08 * (2.0 * noise as f32 / u32::MAX as f32 - 1.0)) / 1.08;
        let fade = (i.min(8 * 22050 - 1 - i) as f32 / 220.0).min(1.0);
        last * 0.32 * fade
    });
    write_wav(&output.join("bells.wav"), 2 * 22050, |i| {
        let t = i as f32 / 22050.0;
        [(0.0, 659.25), (0.25, 830.61), (0.5, 987.77)]
            .into_iter()
            .map(|(start, hz)| {
                if t < start {
                    return 0.0;
                }
                let dt = t - start;
                let phase = dt * hz * std::f32::consts::TAU;
                0.19 * (phase.sin() + 0.28 * (2.76 * phase).sin()) * (-5.5 * dt).exp()
            })
            .sum()
    });
    #[cfg(windows)]
    {
        println!("cargo:rerun-if-changed=app_icon.ico");
        winresource::WindowsResource::new()
            .set_icon("app_icon.ico")
            .set("ProductName", "Smart Pomodoro")
            .set("FileDescription", "Smart Pomodoro focus timer")
            .compile()
            .expect("embed the Windows application icon");
    }
}

fn write_wav(path: &std::path::Path, count: usize, mut sample: impl FnMut(usize) -> f32) {
    let mut bytes = Vec::with_capacity(44 + count * 2);
    let size = (count * 2) as u32;
    bytes.extend_from_slice(b"RIFF");
    bytes.extend_from_slice(&(36 + size).to_le_bytes());
    bytes.extend_from_slice(b"WAVEfmt \x10\0\0\0\x01\0\x01\0");
    bytes.extend_from_slice(&22050u32.to_le_bytes());
    bytes.extend_from_slice(&44100u32.to_le_bytes());
    bytes.extend_from_slice(b"\x02\0\x10\0data");
    bytes.extend_from_slice(&size.to_le_bytes());
    for i in 0..count {
        bytes.extend_from_slice(&((sample(i).clamp(-1.0, 1.0) * 32767.0) as i16).to_le_bytes());
    }
    std::fs::write(path, bytes).expect("write the bundled sound");
}
