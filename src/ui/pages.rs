use super::*;

fn priority(value: i32) -> &'static str {
    match value {
        2 => "High",
        0 => "Low",
        _ => "Normal",
    }
}

impl App {
    pub(super) fn tasks_page(&mut self, ui: &mut Ui, c: &mut Engine, p: Palette) {
        let editor_card = p.card().show(ui, |ui| {
            ui.set_min_width(ui.available_width());
            ui.label(heading(
                if self.editor.id.is_some() {
                    "Edit task"
                } else {
                    "New task"
                },
                20.0,
                p.text,
            ));
            let field = ui.add(
                TextEdit::singleline(&mut self.editor.name)
                    .hint_text("What do you want to work on?")
                    .char_limit(160)
                    .desired_width(f32::INFINITY),
            );
            let enter = field.lost_focus() && ui.input(|i| i.key_pressed(Key::Enter));
            ui.horizontal_wrapped(|ui| {
                ui.label("Estimate");
                ui.add(
                    DragValue::new(&mut self.editor.target)
                        .range(1..=99)
                        .suffix(" sessions"),
                );
                ui.label("Priority");
                ComboBox::from_id_salt("edit priority")
                    .selected_text(priority(self.editor.priority))
                    .width(82.0)
                    .show_ui(ui, |ui| {
                        for v in [2, 1, 0] {
                            ui.selectable_value(&mut self.editor.priority, v, priority(v));
                        }
                    });
                let button = if self.editor.id.is_some() {
                    "Save task"
                } else {
                    "Add task"
                };
                let submit = ui
                    .add_enabled_ui(!self.editor.name.trim().is_empty(), |ui| {
                        primary(ui, button, p)
                    })
                    .inner
                    .clicked();
                if (submit || enter) && !self.editor.name.trim().is_empty() {
                    let result = c.store.edit_task(
                        self.editor.id,
                        &self.editor.name,
                        self.editor.target,
                        self.editor.priority,
                    );
                    match result {
                        Ok(()) => {
                            self.editor = Editor::default();
                            c.revision += 1;
                            action(c, Engine::reconcile_task);
                        }
                        Err(e) => c.error(e),
                    }
                }
                if self.editor.id.is_some() && ui.button("Cancel").clicked() {
                    self.editor = Editor::default();
                }
            });
        });
        let active = self.tasks.iter().filter(|t| !t.done).count();
        ui.horizontal_wrapped(|ui| {
            for (done, label) in [
                (false, format!("In queue ({active})")),
                (true, format!("Completed ({})", self.tasks.len() - active)),
            ] {
                if pill(ui, &label, self.show_done == done, p).clicked() {
                    self.show_done = done;
                }
            }
            ui.add(
                TextEdit::singleline(&mut self.task_search)
                    .hint_text("Find a task")
                    .desired_width(170.0),
            );
        });
        let search = self.task_search.to_lowercase();
        let mut count = 0;
        for task in self
            .tasks
            .iter()
            .filter(|t| t.done == self.show_done && t.key.title.to_lowercase().contains(&search))
        {
            count += 1;
            ui.push_id(task.key.id, |ui| {
                p.card().show(ui, |ui| {
                    ui.set_min_width(ui.available_width());
                    ui.label(heading(&task.key.title, 18.0, p.text));
                    ui.label(small(
                        format!(
                            "{} priority   ·   {} of {} sessions",
                            priority(task.priority),
                            task.completed,
                            task.target
                        ),
                        p.muted,
                    ));
                    ui.horizontal_wrapped(|ui| {
                        if !task.done
                            && ui
                                .add_enabled(
                                    c.timer.status == Status::Ready
                                        || c.timer.phase != Phase::Focus,
                                    Button::new("Use for focus"),
                                )
                                .clicked()
                        {
                            action(c, |c| c.select_task(Some(task.key.clone())));
                            self.page = Page::Focus;
                        }
                        if ui
                            .button(if task.done { "Reopen" } else { "Mark done" })
                            .clicked()
                        {
                            action(c, |c| {
                                c.store.conn.execute(
                                    "UPDATE tasks SET is_done=? WHERE id=?",
                                    rusqlite::params![!task.done, task.key.id],
                                )?;
                                c.revision += 1;
                                c.reconcile_task()
                            });
                        }
                        if ui.button("Edit").clicked() {
                            self.editor = Editor {
                                id: Some(task.key.id),
                                name: task.key.title.clone(),
                                target: task.target,
                                priority: task.priority,
                            };
                            ui.scroll_to_rect(editor_card.response.rect, Some(Align::TOP));
                        }
                        if ui.button("Delete").clicked() {
                            self.confirm = Some(Confirm::Delete(task.key.clone()));
                        }
                    });
                });
            });
        }
        if count == 0 {
            ui.label(small(
                if !self.task_search.is_empty() {
                    "No matching tasks."
                } else if self.show_done {
                    "Completed tasks will appear here."
                } else {
                    "Add your first task above."
                },
                p.muted,
            ));
        }
    }

    pub(super) fn insights(&mut self, ui: &mut Ui, c: &mut Engine, p: Palette) {
        let week_minutes = self.summary.week.iter().map(|(_, m)| m).sum();
        p.card().show(ui, |ui| {
            ui.set_min_width(ui.available_width());
            ui.label(heading("Focus this week", 21.0, p.text));
            ui.label(heading(duration(week_minutes), 34.0, p.accent));
            ui.label(small("Last 7 days, including today", p.muted));
            chart(ui, &self.summary, p);
        });
        ui.columns(3, |cols| {
            for (col, (title, value)) in cols.iter_mut().zip([
                ("Current streak", format!("{} days", self.summary.streak)),
                ("Lifetime sessions", self.summary.lifetime.to_string()),
                (
                    "Focus score today",
                    if self.summary.cycles == 0 {
                        "—".into()
                    } else {
                        format!("{:.0}%", self.summary.focus_score)
                    },
                ),
            ]) {
                p.card().show(col, |ui| {
                    ui.set_min_width(ui.available_width());
                    ui.label(small(title, p.muted));
                    ui.label(heading(value, 23.0, p.text));
                });
            }
        });
        p.card().show(ui, |ui| {
            ui.set_min_width(ui.available_width());
            let unlocked = self.summary.badges.iter().filter(|(_, _, b)| *b).count();
            ui.horizontal_wrapped(|ui| {
                ui.label(heading("Achievements", 20.0, p.text));
                ui.label(small(
                    format!("{unlocked} of {} earned", self.summary.badges.len()),
                    p.muted,
                ));
            });
            for (name, requirement, unlocked) in &self.summary.badges {
                ui.separator();
                ui.horizontal_wrapped(|ui| {
                    ui.label(heading(
                        name,
                        16.0,
                        if *unlocked { p.accent } else { p.text },
                    ));
                    ui.label(small(requirement, p.muted));
                    if *unlocked {
                        ui.label(small("Earned", p.accent));
                    }
                });
            }
        });
        if c.prefs.activity || !self.summary.activity.is_empty() {
            self.activity_card(ui, p);
        }
    }

    pub(super) fn history_page(&mut self, ui: &mut Ui, c: &mut Engine, p: Palette) {
        let before = self.filter.clone();
        ui.horizontal_wrapped(|ui| {
            ui.add(
                TextEdit::singleline(&mut self.filter.search)
                    .hint_text("Search task names")
                    .desired_width(185.0),
            );
            ComboBox::from_id_salt("history mode")
                .width(110.0)
                .selected_text(self.filter.phase.map_or("All sessions", Phase::label))
                .show_ui(ui, |ui| {
                    ui.selectable_value(&mut self.filter.phase, None, "All sessions");
                    for v in Phase::ALL {
                        ui.selectable_value(&mut self.filter.phase, Some(v), v.label());
                    }
                });
            let periods = [
                (None, "All dates"),
                (Some(1), "Today"),
                (Some(7), "Last 7 days"),
                (Some(30), "Last 30 days"),
            ];
            ComboBox::from_id_salt("history range")
                .width(110.0)
                .selected_text(periods.iter().find(|r| r.0 == self.filter.days).unwrap().1)
                .show_ui(ui, |ui| {
                    for (value, label) in periods {
                        ui.selectable_value(&mut self.filter.days, value, label);
                    }
                });
            if primary(ui, "Export CSV", p)
                .on_hover_text("Export all matching sessions")
                .clicked()
            {
                self.pick(ui.ctx(), Pick::Export(self.filter.clone()));
            }
        });
        if before != self.filter {
            self.filter.page = 0;
        }
        let key = (c.revision, self.filter.clone());
        if self.history_key.as_ref() != Some(&key) {
            match c.store.history(&self.filter, c.day) {
                Ok((count, rows)) => {
                    self.history_count = count;
                    self.history = rows;
                    self.history_key = Some(key);
                }
                Err(e) => c.error(e),
            }
        }
        let pages = self.history_count.div_ceil(PAGE_SIZE).max(1);
        ui.horizontal_wrapped(|ui| {
            ui.label(small(
                format!("{} matching sessions", self.history_count),
                p.muted,
            ));
            if pages > 1 {
                if ui
                    .add_enabled(self.filter.page > 0, Button::new("Previous"))
                    .clicked()
                {
                    self.filter.page -= 1;
                }
                ui.label(format!("{} / {pages}", self.filter.page + 1));
                if ui
                    .add_enabled(self.filter.page + 1 < pages, Button::new("Next"))
                    .clicked()
                {
                    self.filter.page += 1;
                }
            }
        });
        p.card().show(ui, |ui| {
            ui.set_min_width(ui.available_width());
            if self.history.is_empty() {
                ui.label("No sessions match these filters.");
                return;
            }
            for (i, s) in self.history.iter().enumerate() {
                if i > 0 {
                    ui.separator();
                }
                let label = if s.task.is_empty() {
                    s.phase.as_str()
                } else {
                    s.task.as_str()
                };
                ui.horizontal(|ui| {
                    let name_width = (ui.available_width() - 100.0).max(80.0);
                    ui.add_sized(
                        [name_width, 20.0],
                        Label::new(heading(label, 16.0, p.text))
                            .halign(Align::Min)
                            .truncate(),
                    )
                    .on_hover_text(label);
                    ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                        ui.label(heading(duration(s.minutes), 16.0, p.accent));
                    });
                });
                let end = s.end.replace('T', " ");
                ui.label(small(
                    format!(
                        "{}   ·   {}{}",
                        end.get(..16).unwrap_or(&end),
                        s.phase,
                        if s.interrupted {
                            "   ·   Paused during session"
                        } else {
                            ""
                        }
                    ),
                    p.muted,
                ));
            }
        });
    }
}
