use super::*;

impl App {
    pub(super) fn settings(&mut self, ui: &mut Ui, c: &mut Engine, p: Palette) {
        ui.horizontal_wrapped(|ui| {
            let changed = self.draft != c.prefs;
            if ui
                .add_enabled_ui(changed, |ui| primary(ui, "Save settings", p))
                .inner
                .clicked()
            {
                match c.configure(self.draft.clone()) {
                    Ok(()) => {
                        self.draft = c.prefs.clone();
                        c.note("Settings saved.");
                    }
                    Err(e) => c.error(e),
                }
            }
            if ui
                .add_enabled(changed, Button::new("Discard changes"))
                .clicked()
            {
                self.draft = c.prefs.clone();
            }
            if changed {
                ui.label(small("Unsaved changes", p.accent));
            }
        });
        p.card().show(ui, |ui| {
            ui.set_min_width(ui.available_width());
            ui.label(heading("Timer intervals", 20.0, p.text));
            ui.horizontal_wrapped(|ui| {
                for (focus, short, long) in [(25, 5, 15), (35, 10, 20), (45, 15, 30)] {
                    let chosen = (self.draft.focus, self.draft.short, self.draft.long)
                        == (focus, short, long);
                    if pill(ui, &format!("{focus} / {short}"), chosen, p).clicked() {
                        self.draft.focus = focus;
                        self.draft.short = short;
                        self.draft.long = long;
                    }
                }
            });
            Grid::new("intervals")
                .num_columns(2)
                .spacing(vec2(20.0, 8.0))
                .show(ui, |ui| {
                    for (label, value, max) in [
                        ("Focus duration", &mut self.draft.focus, 180),
                        ("Short break", &mut self.draft.short, 60),
                        ("Long break", &mut self.draft.long, 90),
                    ] {
                        ui.label(label);
                        ui.add(DragValue::new(value).range(1..=max).suffix(" min"));
                        ui.end_row();
                    }
                    ui.label("Long break every");
                    ui.add(
                        DragValue::new(&mut self.draft.every)
                            .range(1..=12)
                            .suffix(" sessions"),
                    );
                    ui.end_row();
                    ui.label("Daily goal");
                    ui.add(
                        DragValue::new(&mut self.draft.goal)
                            .range(1..=50)
                            .suffix(" sessions"),
                    );
                    ui.end_row();
                    ui.label("Idle pause after");
                    ui.add(
                        DragValue::new(&mut self.draft.idle)
                            .range(0..=60)
                            .suffix(" min"),
                    )
                    .on_hover_text("Set to 0 to disable idle detection.");
                    ui.end_row();
                });
            ui.checkbox(&mut self.draft.auto_break, "Start breaks automatically");
            ui.checkbox(
                &mut self.draft.auto_focus,
                "Start focus automatically after breaks",
            );
        });
        p.card().show(ui, |ui| {
            ui.set_min_width(ui.available_width());
            ui.label(heading("Appearance", 20.0, p.text));
            ui.horizontal_wrapped(|ui| {
                for (value, label) in [(false, "Light"), (true, "Dark")] {
                    if pill(ui, label, self.draft.dark == value, p).clicked() {
                        self.draft.dark = value;
                    }
                }
                ComboBox::from_id_salt("accent")
                    .selected_text(&self.draft.accent)
                    .show_ui(ui, |ui| {
                        for name in ACCENTS {
                            ui.selectable_value(&mut self.draft.accent, name.into(), name);
                        }
                    });
            });
            ui.checkbox(&mut self.draft.on_top, "Keep the window on top");
            ui.collapsing("Focus desk sections", |ui| {
                for (value, label) in [
                    (&mut self.draft.show_goal, "Daily goal"),
                    (&mut self.draft.show_kpis, "Focus totals and weekly chart"),
                    (&mut self.draft.show_streak, "Current streak"),
                    (&mut self.draft.show_tasks, "Task queue"),
                    (&mut self.draft.show_schedule, "Schedule image"),
                    (&mut self.draft.show_activity, "Window activity"),
                ] {
                    ui.checkbox(value, label);
                }
            });
        });
        p.card().show(ui, |ui| {
            ui.set_min_width(ui.available_width());
            ui.label(heading("Sound and notifications", 20.0, p.text));
            ui.checkbox(
                &mut self.draft.sound,
                "Play a sound when the timer finishes",
            );
            ui.checkbox(&mut self.draft.rain, "Play ambient rain during focus");
            ui.horizontal_wrapped(|ui| {
                ComboBox::from_id_salt("tone")
                    .selected_text(&self.draft.tone)
                    .show_ui(ui, |ui| {
                        for name in ["Classic Chime", "Christmas Bells", "Custom Audio"] {
                            ui.selectable_value(&mut self.draft.tone, name.into(), name);
                        }
                    });
                if ui.button("Choose audio…").clicked() {
                    self.pick(ui.ctx(), Pick::Audio);
                }
                if ui.button("Preview sound").clicked() {
                    handle(c, audio::alarm(&self.draft));
                }
            });
            if self.draft.tone == "Custom Audio" {
                ui.label(small(
                    if self.draft.audio_file.is_empty() {
                        "Choose a WAV or MP3 file."
                    } else {
                        &self.draft.audio_file
                    },
                    p.muted,
                ));
            }
            ui.collapsing("Telegram alerts", |ui| {
                ui.label("Bot token");
                ui.add(
                    TextEdit::singleline(&mut self.draft.telegram_token)
                        .password(true)
                        .desired_width(310.0),
                );
                ui.label("Chat ID");
                ui.add(TextEdit::singleline(&mut self.draft.telegram_chat).desired_width(240.0));
                if ui
                    .add_enabled(
                        !self.draft.telegram_token.trim().is_empty()
                            && !self.draft.telegram_chat.trim().is_empty(),
                        Button::new("Send test alert"),
                    )
                    .clicked()
                {
                    send_telegram(
                        ui.ctx().clone(),
                        self.send.clone(),
                        &self.draft,
                        "Smart Pomodoro test alert.".into(),
                        true,
                    );
                }
            });
        });
        p.card().show(ui, |ui| {
            ui.set_min_width(ui.available_width());
            ui.label(heading("Local data", 20.0, p.text));
            ui.checkbox(
                &mut self.draft.activity,
                "Track active windows during timed sessions",
            );
            ui.label(small(c.store.directory.display().to_string(), p.muted));
            if ui.button("Back up database…").clicked() {
                self.pick(ui.ctx(), Pick::Backup);
            }
        });
        ui.label(small(
            "Ctrl+Space to start or pause   ·   Ctrl+R to reset",
            p.muted,
        ));
        if self.draft != c.prefs && primary(ui, "Save changes", p).clicked() {
            match c.configure(self.draft.clone()) {
                Ok(()) => {
                    self.draft = c.prefs.clone();
                    c.note("Settings saved.");
                }
                Err(e) => c.error(e),
            }
        }
    }
}
