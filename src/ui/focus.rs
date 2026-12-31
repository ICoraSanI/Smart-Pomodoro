use super::*;

impl App {
    pub(super) fn focus(&mut self, ui: &mut Ui, c: &mut Engine, p: Palette) {
        let side = c.prefs.show_goal
            || c.prefs.show_streak
            || c.prefs.show_tasks
            || c.prefs.show_kpis
            || (c.prefs.show_activity && c.prefs.activity);
        if side && ui.available_width() >= 675.0 {
            ui.columns(2, |cols| {
                self.timer_card(&mut cols[0], c, p);
                self.schedule_card(&mut cols[0], c, p);
                self.focus_side(&mut cols[1], c, p);
            });
        } else {
            self.timer_card(ui, c, p);
            self.focus_side(ui, c, p);
            self.schedule_card(ui, c, p);
        }
    }

    fn timer_card(&mut self, ui: &mut Ui, c: &mut Engine, p: Palette) {
        let timer = c.live(Instant::now());
        Frame::new()
            .fill(p.hero)
            .corner_radius(17)
            .inner_margin(18)
            .show(ui, |ui| {
                ui.set_min_width(ui.available_width());
                ui.vertical_centered(|ui| {
                    ui.horizontal_wrapped(|ui| {
                        for phase in Phase::ALL {
                            let selected = phase == timer.phase;
                            let ink = if selected {
                                p.hero
                            } else {
                                Color32::from_rgb(212, 229, 216)
                            };
                            let button =
                                Button::new(RichText::new(phase.label()).color(ink).size(14.0))
                                    .fill(if selected { p.bright } else { p.hero })
                                    .stroke(Stroke::new(
                                        1.0_f32,
                                        if selected {
                                            p.bright
                                        } else {
                                            Color32::from_rgb(81, 112, 97)
                                        },
                                    ))
                                    .corner_radius(7);
                            if ui.add(button).clicked() && !selected {
                                self.request_reset(c, phase);
                            }
                        }
                    });
                    ui.add_space(4.0);
                    dial(ui, &timer, p);
                    let round = if timer.phase == Phase::Focus {
                        timer.cycles % u64::from(c.prefs.every) + 1
                    } else {
                        timer.cycles.saturating_sub(1) % u64::from(c.prefs.every) + 1
                    };
                    ui.label(small(
                        format!("Session {round} of {} before a long break", c.prefs.every),
                        Color32::from_rgb(197, 218, 202),
                    ));
                    ui.add_space(6.0);
                    let start = match timer.status {
                        Status::Ready if timer.phase == Phase::Focus => "Start focus",
                        Status::Ready => "Start break",
                        Status::Running => "Pause",
                        Status::Paused => "Resume",
                    };
                    if ui
                        .add(
                            Button::new(heading(start, 17.0, p.hero))
                                .fill(p.bright)
                                .stroke(Stroke::NONE)
                                .corner_radius(9)
                                .min_size(vec2(ui.available_width().min(250.0), 43.0)),
                        )
                        .on_hover_text("Ctrl+Space")
                        .clicked()
                    {
                        action(c, Engine::toggle);
                    }
                    ui.horizontal_wrapped(|ui| {
                        for (id, label) in [(0, "+5 min"), (1, "Reset"), (2, "Skip break")] {
                            if id == 2 && timer.phase == Phase::Focus {
                                continue;
                            }
                            let b = Button::new(
                                RichText::new(label)
                                    .color(Color32::from_rgb(230, 239, 231))
                                    .size(14.0),
                            )
                            .fill(p.hero)
                            .stroke(Stroke::new(1.0_f32, Color32::from_rgb(83, 111, 98)))
                            .corner_radius(7);
                            if ui.add(b).clicked() {
                                match id {
                                    0 => action(c, Engine::extend),
                                    1 => self.request_reset(c, timer.phase),
                                    _ => action(c, |c| c.reset(Phase::Focus)),
                                }
                            }
                        }
                    });
                });
            });
        p.card().show(ui, |ui| {
            ui.set_min_width(ui.available_width());
            ui.label(heading("Session task", 17.0, p.text));
            let selectable = timer.phase != Phase::Focus || timer.status == Status::Ready;
            ui.add_enabled_ui(selectable, |ui| {
                ComboBox::from_id_salt("session task")
                    .width(ui.available_width())
                    .truncate()
                    .selected_text(
                        timer
                            .task
                            .as_ref()
                            .map_or("General Focus", |task| &task.title),
                    )
                    .show_ui(ui, |ui| {
                        if ui
                            .selectable_label(timer.task.is_none(), "General Focus")
                            .clicked()
                        {
                            action(c, |c| c.select_task(None));
                        }
                        for task in self.tasks.iter().filter(|t| !t.done) {
                            ui.push_id(task.key.id, |ui| {
                                if ui
                                    .selectable_label(
                                        timer.task.as_ref().is_some_and(|t| t.id == task.key.id),
                                        &task.key.title,
                                    )
                                    .clicked()
                                {
                                    action(c, |c| c.select_task(Some(task.key.clone())));
                                }
                            });
                        }
                    });
            });
        });
    }

    fn focus_side(&mut self, ui: &mut Ui, c: &mut Engine, p: Palette) {
        if c.prefs.show_goal || c.prefs.show_streak || c.prefs.show_kpis {
            p.card().show(ui, |ui| {
                ui.set_min_width(ui.available_width());
                ui.horizontal(|ui| {
                    ui.label(heading("Today", 20.0, p.text));
                    if c.prefs.show_goal {
                        ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                            if ui.button("Edit goal").clicked() {
                                self.edit_goal = Some(self.summary.goal);
                            }
                        });
                    }
                });
                if c.prefs.show_goal {
                    ui.horizontal(|ui| {
                        ui.label(heading(
                            format!("{} / {}", self.summary.cycles, self.summary.goal),
                            32.0,
                            p.text,
                        ));
                        ui.label(small("focus sessions", p.muted));
                    });
                    progress(
                        ui,
                        self.summary.cycles as f32 / self.summary.goal.max(1) as f32,
                        p,
                    );
                }
                if c.prefs.show_kpis || c.prefs.show_streak {
                    ui.add_space(6.0);
                    ui.horizontal_wrapped(|ui| {
                        if c.prefs.show_kpis {
                            ui.label(heading(duration(self.summary.minutes), 17.0, p.accent));
                            ui.label(small("focused", p.muted));
                        }
                        if c.prefs.show_streak {
                            ui.label(heading(format!("{}d", self.summary.streak), 17.0, p.accent));
                            ui.label(small("streak", p.muted));
                        }
                    });
                }
            });
        }
        if c.prefs.show_tasks {
            p.card().show(ui, |ui| {
                ui.set_min_width(ui.available_width());
                ui.horizontal(|ui| {
                    ui.label(heading("Up next", 20.0, p.text));
                    ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                        if ui.button("Open planner").clicked() {
                            self.page = Page::Tasks;
                        }
                    });
                });
                let open: Vec<_> = self.tasks.iter().filter(|t| !t.done).take(4).collect();
                if open.is_empty() {
                    ui.label(small("Your task queue is empty.", p.muted));
                    if primary(ui, "Add a task", p).clicked() {
                        self.page = Page::Tasks;
                        self.show_done = false;
                    }
                } else {
                    for task in open {
                        ui.push_id(task.key.id, |ui| {
                            ui.separator();
                            ui.add(Label::new(heading(&task.key.title, 16.0, p.text)).truncate())
                                .on_hover_text(&task.key.title);
                            ui.horizontal_wrapped(|ui| {
                                ui.label(small(
                                    format!("{} of {} sessions", task.completed, task.target),
                                    p.muted,
                                ));
                                let allow = c.timer.status == Status::Ready
                                    || c.timer.phase != Phase::Focus;
                                let selected =
                                    c.timer.task.as_ref().is_some_and(|t| t.id == task.key.id);
                                if ui
                                    .add_enabled(
                                        allow && !selected,
                                        Button::new(if selected {
                                            "Selected"
                                        } else {
                                            "Select task"
                                        }),
                                    )
                                    .clicked()
                                {
                                    action(c, |c| c.select_task(Some(task.key.clone())));
                                }
                            });
                        });
                    }
                }
            });
        }
        if c.prefs.show_kpis {
            self.week_card(ui, p);
        }
        if c.prefs.show_activity && (c.prefs.activity || !self.summary.activity.is_empty()) {
            self.activity_card(ui, p);
        }
    }

    fn schedule_card(&mut self, ui: &mut Ui, c: &mut Engine, p: Palette) {
        if c.prefs.show_schedule {
            p.card().show(ui, |ui| {
                ui.set_min_width(ui.available_width());
                ui.horizontal_wrapped(|ui| {
                    ui.label(heading("Schedule", 18.0, p.text));
                    ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                        if ui
                            .button(if c.prefs.schedule.is_empty() {
                                "Attach image"
                            } else {
                                "Change image"
                            })
                            .clicked()
                        {
                            self.pick(ui.ctx(), Pick::Schedule);
                        }
                    });
                });
                if !c.prefs.schedule.is_empty() {
                    if self.schedule_path != c.prefs.schedule {
                        self.schedule_path = c.prefs.schedule.clone();
                        match desktop::load_schedule(&crate::store::schedule_file(
                            &c.store.directory,
                            &self.schedule_path,
                        )) {
                            Ok(im) => {
                                self.schedule = Some(ui.ctx().load_texture(
                                    "Schedule image",
                                    im,
                                    TextureOptions::LINEAR,
                                ))
                            }
                            Err(e) => {
                                self.schedule = None;
                                c.error(e);
                            }
                        }
                    }
                    if let Some(tex) = &self.schedule {
                        let size = tex.size_vec2();
                        let scale = (ui.available_width() / size.x).min(160.0 / size.y).min(1.0);
                        if ui
                            .add(Image::new((tex.id(), size * scale)).sense(Sense::click()))
                            .on_hover_text("Open full schedule")
                            .clicked()
                        {
                            self.large_schedule = true;
                        }
                    }
                }
            });
        }
    }

    fn week_card(&self, ui: &mut Ui, p: Palette) {
        p.card().show(ui, |ui| {
            ui.set_min_width(ui.available_width());
            ui.horizontal_wrapped(|ui| {
                ui.label(heading("Last 7 days", 18.0, p.text));
                let total = self.summary.week.iter().map(|(_, m)| m).sum();
                ui.label(small(format!("{} focused", duration(total)), p.muted));
            });
            chart(ui, &self.summary, p);
        });
    }

    pub(super) fn activity_card(&mut self, ui: &mut Ui, p: Palette) {
        p.card().show(ui, |ui| {
            ui.set_min_width(ui.available_width());
            ui.label(heading("Window activity today", 18.0, p.text));
            ui.horizontal(|ui| {
                for mode in ["Focus", "Break"] {
                    if pill(ui, mode, self.activity_mode == mode, p).clicked() {
                        self.activity_mode = mode.into();
                    }
                }
            });
            let mut rows = 0;
            for (_, app, sec) in self
                .summary
                .activity
                .iter()
                .filter(|(mode, _, _)| mode == &self.activity_mode)
            {
                rows += 1;
                ui.label(format!("{app}  ·  {}m {:02}s", sec / 60, sec % 60));
            }
            if rows == 0 {
                ui.label(small(
                    "No window activity recorded for this mode today.",
                    p.muted,
                ));
            }
        });
    }
}
