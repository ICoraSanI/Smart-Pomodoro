use super::Page;
use crate::model::{Prefs, Status, Summary, Timer};
use eframe::egui::*;
use std::f32::consts::{FRAC_PI_2, TAU};

pub const ACCENTS: [&str; 5] = [
    "Emerald",
    "Electric Blue",
    "Royal Purple",
    "Sunset Amber",
    "Crimson Rose",
];
fn rgb(hex: u32) -> Color32 {
    Color32::from_rgb((hex >> 16) as u8, (hex >> 8) as u8, hex as u8)
}

#[derive(Clone, Copy)]
pub struct Palette {
    pub bg: Color32,
    pub panel: Color32,
    pub line: Color32,
    pub text: Color32,
    pub muted: Color32,
    pub accent: Color32,
    pub tint: Color32,
    pub bright: Color32,
    pub hero: Color32,
}
impl Palette {
    pub fn from(prefs: &Prefs) -> Self {
        let (ink, light) = match prefs.accent.as_str() {
            "Electric Blue" => (0x285da0, 0x9bc7ff),
            "Royal Purple" => (0x72549c, 0xcfb6f0),
            "Sunset Amber" => (0x905e19, 0xf1c983),
            "Crimson Rose" => (0xa44661, 0xf5b7c5),
            _ => (0x196c53, 0x9fe5bc),
        };
        let (bg, panel, line, text, muted) = if prefs.dark {
            (0x131d1c, 0x1d2a27, 0x354640, 0xeaf0e8, 0xb0c3b9)
        } else {
            (0xf6f7f3, 0xffffff, 0xdbe2da, 0x1c3028, 0x52665c)
        };
        let accent = rgb(if prefs.dark { light } else { ink });
        Self {
            bg: rgb(bg),
            panel: rgb(panel),
            line: rgb(line),
            text: rgb(text),
            muted: rgb(muted),
            accent,
            tint: rgb(panel).lerp_to_gamma(accent, if prefs.dark { 0.13 } else { 0.10 }),
            bright: rgb(light),
            hero: rgb(0x173a32),
        }
    }
    pub fn card(self) -> Frame {
        Frame::new()
            .fill(self.panel)
            .stroke(Stroke::new(1.0_f32, self.line))
            .corner_radius(14)
            .inner_margin(18)
    }
}

pub fn fonts(ctx: &Context) {
    let mut defs = FontDefinitions::default();
    let dir = std::env::var_os("WINDIR")
        .map(std::path::PathBuf::from)
        .unwrap_or_default()
        .join("Fonts");
    for (name, file) in [("Segoe", "segoeui.ttf"), ("Segoe Semibold", "seguisb.ttf")] {
        if let Ok(bytes) = std::fs::read(dir.join(file)) {
            defs.font_data
                .insert(name.into(), FontData::from_owned(bytes).into());
        }
    }
    if defs.font_data.contains_key("Segoe") {
        defs.families
            .entry(FontFamily::Proportional)
            .or_default()
            .insert(0, "Segoe".into());
    }
    let mut heading = defs.families[&FontFamily::Proportional].clone();
    if defs.font_data.contains_key("Segoe Semibold") {
        heading.insert(0, "Segoe Semibold".into());
    }
    defs.families
        .insert(FontFamily::Name("Heading".into()), heading);
    ctx.set_fonts(defs);
}

pub fn theme(ctx: &Context, prefs: &Prefs) {
    let p = Palette::from(prefs);
    let mut visuals = if prefs.dark {
        Visuals::dark()
    } else {
        Visuals::light()
    };
    visuals.panel_fill = p.bg;
    visuals.window_fill = p.panel;
    visuals.override_text_color = Some(p.text);
    visuals.extreme_bg_color = p.bg;
    visuals.faint_bg_color = p.tint;
    visuals.selection.bg_fill = p.accent;
    visuals.selection.stroke =
        Stroke::new(1.0_f32, if prefs.dark { p.hero } else { Color32::WHITE });
    visuals.widgets.noninteractive.bg_stroke = Stroke::new(1.0_f32, p.line);
    visuals.widgets.inactive.weak_bg_fill = p.panel;
    visuals.widgets.inactive.bg_fill = p.bg;
    visuals.widgets.inactive.bg_stroke = Stroke::new(1.0_f32, p.line);
    visuals.widgets.hovered.weak_bg_fill = p.tint;
    visuals.widgets.hovered.bg_stroke = Stroke::new(1.0_f32, p.accent);
    visuals.hyperlink_color = p.accent;
    ctx.set_visuals(visuals);
    ctx.style_mut(|s| {
        s.spacing.item_spacing = vec2(8.0, 8.0);
        s.spacing.button_padding = vec2(12.0, 6.0);
        s.spacing.interact_size.y = 30.0;
        s.text_styles
            .insert(TextStyle::Body, FontId::proportional(15.0));
        s.text_styles
            .insert(TextStyle::Button, FontId::proportional(15.0));
    });
}

pub fn heading(text: impl Into<String>, size: f32, color: Color32) -> RichText {
    RichText::new(text)
        .font(FontId::new(size, FontFamily::Name("Heading".into())))
        .color(color)
}
pub fn small(text: impl Into<String>, color: Color32) -> RichText {
    RichText::new(text).size(13.0).color(color)
}
pub fn primary(ui: &mut Ui, label: &str, p: Palette) -> Response {
    let ink = if p.accent == p.bright {
        p.hero
    } else {
        Color32::WHITE
    };
    ui.add(
        Button::new(heading(label, 15.0, ink))
            .fill(p.accent)
            .stroke(Stroke::NONE)
            .corner_radius(8)
            .min_size(vec2(90.0, 36.0)),
    )
}
pub fn pill(ui: &mut Ui, label: &str, selected: bool, p: Palette) -> Response {
    ui.add(
        Button::new(RichText::new(label).size(14.0).color(if selected {
            p.accent
        } else {
            p.muted
        }))
        .corner_radius(7)
        .fill(if selected { p.tint } else { p.panel })
        .stroke(Stroke::new(
            1.0_f32,
            if selected { p.accent } else { p.line },
        )),
    )
}
pub fn duration(minutes: f64) -> String {
    let m = minutes.round() as u64;
    match (m / 60, m % 60) {
        (0, _) => format!("{m}m"),
        (h, 0) => format!("{h}h"),
        (h, rest) => format!("{h}h {rest}m"),
    }
}
pub fn progress(ui: &mut Ui, value: f32, p: Palette) {
    let (r, _) = ui.allocate_exact_size(vec2(ui.available_width(), 7.0), Sense::hover());
    ui.painter().rect_filled(r, 4.0, p.line);
    if value > 0.0 {
        ui.painter().rect_filled(
            Rect::from_min_size(r.min, vec2(r.width() * value.clamp(0.0, 1.0), r.height())),
            4.0,
            p.accent,
        );
    }
}

pub fn dial(ui: &mut Ui, t: &Timer, p: Palette) {
    let size = ui.available_width().min(244.0);
    let (rect, resp) = ui.allocate_exact_size(vec2(size, size), Sense::hover());
    resp.widget_info(|| {
        WidgetInfo::labeled(
            WidgetType::Label,
            true,
            format!("{} remaining {}", t.phase.label(), t.display()),
        )
    });
    let painter = ui.painter();
    let c = rect.center();
    let radius = size * 0.43;
    let track = rgb(0x37594e);
    painter.circle_stroke(c, radius, Stroke::new(5.5_f32, track));
    let fraction = t.left_ms as f32 / t.total_ms.max(1) as f32;
    let angle = |x: f32| Vec2::angled(x * TAU - FRAC_PI_2);
    let line: Vec<_> = (0..=120)
        .map(|i| c + angle(fraction * i as f32 / 120.0) * radius)
        .collect();
    painter.add(Shape::line(line, Stroke::new(5.5_f32, p.bright)));
    for i in 0..60 {
        let v = angle(i as f32 / 60.0);
        let major = i % 5 == 0;
        painter.line_segment(
            [
                c + v * (radius - 10.0),
                c + v * (radius - if major { 17.0 } else { 13.0 }),
            ],
            Stroke::new(
                if major { 1.6 } else { 1.0_f32 },
                if major { rgb(0x88aa97) } else { track },
            ),
        );
    }
    painter.circle_filled(c + angle(fraction) * radius, 4.5, Color32::WHITE);
    painter.text(
        c + vec2(0.0, -8.0),
        Align2::CENTER_CENTER,
        t.display(),
        FontId::new(size * 0.218, FontFamily::Name("Heading".into())),
        Color32::WHITE,
    );
    let state = match t.status {
        Status::Ready => "Ready",
        Status::Running => "In progress",
        Status::Paused => "Paused",
    };
    painter.text(
        c + vec2(0.0, 32.0),
        Align2::CENTER_CENTER,
        state,
        FontId::proportional(15.0),
        p.bright,
    );
}

pub fn chart(ui: &mut Ui, s: &Summary, p: Palette) {
    let (r, resp) = ui.allocate_exact_size(vec2(ui.available_width(), 146.0), Sense::hover());
    let painter = ui.painter();
    let base = r.bottom() - 24.0;
    let scale = s.week.iter().map(|(_, m)| *m).fold(30.0, f64::max);
    let step = r.width() / 7.0;
    for i in 0..3 {
        let y = base - i as f32 * 47.0;
        painter.line_segment(
            [pos2(r.left(), y), pos2(r.right(), y)],
            Stroke::new(1.0_f32, p.line),
        );
    }
    for (i, (date, mins)) in s.week.iter().enumerate() {
        let x = r.left() + (i as f32 + 0.5) * step;
        let h = (*mins / scale) as f32 * 94.0;
        let w = (step * 0.46).clamp(8.0, 48.0);
        let bar = Rect::from_min_max(
            pos2(x - w / 2.0, base - h.max(2.0)),
            pos2(x + w / 2.0, base),
        );
        painter.rect_filled(
            bar,
            3.0,
            if i == 6 {
                p.accent
            } else {
                p.line.lerp_to_gamma(p.accent, 0.5)
            },
        );
        if *mins > 0.0 {
            painter.text(
                pos2(x, bar.top() - 3.0),
                Align2::CENTER_BOTTOM,
                duration(*mins),
                FontId::proportional(12.0),
                p.muted,
            );
        }
        painter.text(
            pos2(x, base + 8.0),
            Align2::CENTER_TOP,
            date.format("%a").to_string(),
            FontId::proportional(12.0),
            p.muted,
        );
    }
    resp.widget_info(|| {
        WidgetInfo::labeled(
            WidgetType::Label,
            true,
            s.week
                .iter()
                .map(|(date, m)| format!("{date}, {} minutes", m.round()))
                .collect::<Vec<_>>()
                .join(". "),
        )
    });
}

pub fn nav(ui: &mut Ui, page: Page, selected: bool) -> Response {
    let width = ui.available_width();
    let (r, response) = ui.allocate_exact_size(vec2(width, 40.0), Sense::click());
    response.widget_info(|| WidgetInfo::labeled(WidgetType::Button, true, page.label()));
    let response = response.on_hover_cursor(CursorIcon::PointingHand);
    let painter = ui.painter();
    if selected || response.hovered() || response.has_focus() {
        painter.rect_filled(
            r,
            8.0,
            if selected {
                rgb(0x315448)
            } else {
                rgb(0x253e36)
            },
        );
    }
    let c = pos2(r.left() + 19.0, r.center().y);
    let color = if selected {
        rgb(0xc5f0cf)
    } else {
        rgb(0xc2d0c7)
    };
    let pen = Stroke::new(1.6_f32, color);
    let line = |a: Vec2, b: Vec2| painter.line_segment([c + a, c + b], pen);
    match page {
        Page::Focus => {
            painter.circle_stroke(c, 7.0, pen);
            painter.circle_filled(c, 2.4, color);
        }
        Page::Tasks => {
            for y in [-5.0, 0.0, 5.0] {
                painter.circle_filled(c + vec2(-6.0, y), 1.1, color);
                line(vec2(-2.0, y), vec2(7.0, y));
            }
        }
        Page::Insights => {
            for (x, h) in [(-5.0, 2.0), (0.0, -2.0), (5.0, -6.0)] {
                line(vec2(x, 6.0), vec2(x, h));
            }
        }
        Page::History => {
            painter.circle_stroke(c, 7.0, pen);
            line(vec2(0.0, -4.0), Vec2::ZERO);
            line(Vec2::ZERO, vec2(4.0, 2.0));
        }
        Page::Settings => {
            for (y, x) in [(-4.0, -3.0), (4.0, 3.0)] {
                line(vec2(-7.0, y), vec2(7.0, y));
                painter.circle_filled(c + vec2(x, y), 2.6, color);
            }
        }
    }
    painter.text(
        pos2(r.left() + 38.0, r.center().y),
        Align2::LEFT_CENTER,
        page.label(),
        FontId::proportional(16.0),
        if selected { Color32::WHITE } else { color },
    );
    response
}
