# WPF-UI & Windows 11 Fluent Design Standards for Hisn Windows

This reference guides frontend design, accessibility, and visual polish for `Hisn.UI` using the **WPF-UI** library and Microsoft's Windows 11 Fluent Design System.

---

## 1. Core Fluent Visual Hierarchy

1. **Backdrop Materials**:
   - Use `Mica` or `Acrylic` backdrops on the main shell window where supported (`WindowBackdropType="Mica"`).
   - Ensure high readability with proper contrast ratios (WCAG AAA) across both Light and Dark themes.
2. **Typography**:
   - Use clean, modern system typography: Segoe UI Variable for Latin, and Segoe UI / Cairo for Arabic RTL.
   - Distinct typographic scale: `TitleLarge` (28sp), `Title` (20sp), `Subtitle` (16sp), `Body` (14sp), `Caption` (12sp).
3. **No-Emoji UI Rule**:
   - Never use Unicode emojis (🛡️, 🔒, 🚫) in buttons, titles, cards, or notifications.
   - Use clean Fluent vector icons (`ui:SymbolIcon` or SVG paths) exclusively.

---

## 2. Bilingual Design & RTL Support (Arabic & English)

1. **FlowDirection Awareness**:
   - All main containers and views must support `FlowDirection="RightToLeft"` for Arabic and `LeftToRight` for English dynamically.
   - Avoid hardcoded left/right margins or paddings (`Margin="10,0,0,0"`). Use symmetric horizontal spacing or resource-keyed margins.
2. **Resource-Driven Strings**:
   - Never hardcode user-visible strings in XAML.
   - Always bind via dynamic or static resources: `{DynamicResource Strings.ShieldActive}`.

---

## 3. Micro-Interactions & Motion

1. **Transitions**:
   - Fast, subtle easing transitions for cards, status pills, and toggle switches (150ms–250ms).
2. **State Feedback**:
   - Clear visual status states for shields:
     - `Active / Protected`: Accent color glow, solid shield icon.
     - `Warning / Grace Period`: Subtle amber indicator, countdown timer badge.
     - `Error / Tamper`: High-visibility red badge with clear diagnostic message.
