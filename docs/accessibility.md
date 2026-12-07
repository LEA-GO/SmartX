# Accessibility notes

## Colour contrast

The console uses two text tiers rather than three. Hierarchy comes from size, weight and
placement, so no text has to be faded to the point where it becomes hard to read.

Ratios below were measured against WCAG 2.1, which asks for 4.5:1 for normal text and
3:1 for meaningful borders and boundaries.

### Light theme

| Foreground | Background | Ratio | Requirement |
| --- | --- | --- | --- |
| `--ink` `#1c1f21` | `--panel` `#dcded7` | 12.21:1 | 4.5:1 |
| `--ink` `#1c1f21` | `--field` `#c9cbc4` | 10.12:1 | 4.5:1 |
| `--ink-2` `#43474a` | `--panel` | 6.91:1 | 4.5:1 |
| `--ink-2` `#43474a` | `--field` | 5.73:1 | 4.5:1 |
| `--alarm-crit` `#8f1c14` | `--panel` | 6.60:1 | 4.5:1 |
| `--alarm-crit` `#8f1c14` | `--field` | 5.47:1 | 4.5:1 |
| `--alarm-abnormal` `#6b4600` | `--panel` | 6.19:1 | 4.5:1 |
| `--alarm-abnormal` `#6b4600` | `--field` | 5.13:1 | 4.5:1 |
| `--offline` `#4f524b` | `--panel` | 5.86:1 | 4.5:1 |
| `--offline` `#4f524b` | `--field` | 4.86:1 | 4.5:1 |
| `--accent` `#0f5257` | `--panel` | 6.54:1 | 4.5:1 |
| `--rule` `#6e7268` | `--panel` | 3.62:1 | 3:1 (border) |
| `--rule` `#6e7268` | `--field` | 3.00:1 | 3:1 (border) |
| `--ink` | `--well` `#b5b8b0` | 8.25:1 | 4.5:1 |
| `--ink-2` | `--well` | 4.67:1 | 4.5:1 |
| `--offline` | `--offline-wash` `#ced1c8` | 5.14:1 | 4.5:1 |

### Dark theme

| Foreground | Background | Ratio | Requirement |
| --- | --- | --- | --- |
| `--ink` `#e2e5df` | `--panel` `#232623` | 12.02:1 | 4.5:1 |
| `--ink-2` `#a8aca6` | `--panel` | 6.64:1 | 4.5:1 |
| `--alarm-crit` `#ff7c6f` | `--panel` | 6.09:1 | 4.5:1 |
| `--alarm-abnormal` `#e0ab4d` | `--panel` | 7.36:1 | 4.5:1 |
| `--offline` `#92978f` | `--panel` | 5.13:1 | 4.5:1 |
| `--accent` `#63c2c9` | `--panel` | 7.35:1 | 4.5:1 |
| `--rule` `#6c716b` | `--panel` | 3.07:1 | 3:1 (border) |
| `--ink` | `--well` `#141614` | 14.30:1 | 4.5:1 |
| `--ink-2` | `--well` | 7.90:1 | 4.5:1 |
| `--ink-2` | `--field` `#1a1d1a` | 7.38:1 | 4.5:1 |
| `--offline` | `--offline-wash` `#2b2e2a` | 4.61:1 | 4.5:1 |

### How this was measured

Two ways, and the second is the one that matters:

1. The token pairs above were calculated from their hex values using the WCAG relative
   luminance formula. The tables list pairs the palette defines whether or not any text
   is drawn in them, so their lowest rows are not necessarily colours seen on screen.
2. The running dashboard was then audited in the browser. Every element rendering its own
   text was walked, its computed colour compared against the first non-transparent
   background above it, and the result checked against the threshold for its font size and
   weight. Decorative shapes that carry no text — the status dots, the deviation bar, the
   heatmap cells — were excluded.

The second pass covered **461 elements in each theme and found no failures**. The lowest
ratio among the elements it walked was 6.01:1 in the light theme and 5.73:1 in the dark
theme. Those figures sit above some rows of the tables because the pass measures only the
colour pairs rendered at the time: `--ink-2` on `--well`, for example, is listed at 4.67:1
but carries no text.

The sign-in page was audited the same way, with its error state on screen so the field
messages and the failure banner were included: **15 elements in the light theme and 12 in
the dark, no failures**. Its lowest was 6.60:1.

The architectural pillars on the overview were measured the same way in an earlier build, when two of
them were still disabled: **13 text elements in each theme, no failures**. The disabled
pillars put `--ink-2` text on `--field`, at 5.73:1 in the light theme and 7.38:1 in the
dark. Their "Disabled" label used `--offline` on `--offline-wash`, the same pair as an
offline node's status label, at 5.14:1 in the light theme and 4.61:1 in the dark — the
lowest text contrast recorded in these notes, and still above 4.5:1. All three pillars are
available now, so that label no longer appears.

That audit is worth repeating rather than trusting the table, because it caught a real
defect the table could not: buttons that had not re-rendered since a theme switch were
still painted in the previous theme's colour, because changing a custom property does not
restart a running CSS transition. Removing the transition on `background-color` fixed it.

The Network Topology additions reuse pairs from the tables rather than adding new ones. The visit-order
chips put `--ink` on `--well` (8.25:1 light, 14.30:1 dark), their depth badges `--ink-2` on
`--panel` (6.91:1 and 6.64:1), and a zone with nodes missing shows its count in
`--alarm-crit` on `--panel` (6.60:1 and 6.09:1). The zone names on the site plan were first
drawn in `--ink-2` at 75% opacity, which works out at about 3:1 on `--well` in the light
theme; the opacity was removed, so they now measure 4.67:1 like the node names beside them.

The `--well` tone behind sparklines and the deviation bar has the least headroom of the
surfaces: `--ink` on it measures 8.25:1 in the light theme and 14.30:1 in the dark one,
but `--ink-2` on it measures only 4.67:1 and 7.90:1. No text is placed on it.

## Beyond colour

- **State is never signalled by colour alone.** Every node carries a written status
  ("Normal", "Warning", "Critical", "Offline") next to the colour, plus a deviation bar
  and the shape of its own sparkline.
- **Node diagnostics work from the keyboard.** Each tile is a `button` with
  `aria-pressed`, so it is reachable by Tab and activated with Enter or Space. Selecting
  one opens a detail panel that takes focus, announces itself with `aria-live="polite"`,
  and closes on Escape as well as its Close button. It replaces a `title` tooltip, which
  keyboard and touch users cannot reach at all.
- **The tab bar follows the ARIA tabs pattern**: arrow keys move between tabs, Home and
  End jump to the ends, and a roving `tabindex` means Tab steps past the whole bar in one
  press.
- **A skip link** jumps past the header to the main content.
- **Reduced motion** is honoured: the spinner and skeleton animations stop when the
  operating system asks for reduced motion.
- **Live regions**: the alert feed is a `log` with `aria-live="polite"`, so new alerts are
  announced without interrupting.

## Signing in

- **The password can be revealed.** The toggle beside the field is a real `button` with
  `aria-pressed` and a label that says which action it will perform, so its state is
  announced rather than only drawn. It is a button and not a checkbox because it performs
  an action on another control.
- **Errors are reported against the field they belong to**, each in a `role="alert"` span,
  with a summary above the form. Nothing is reported until the form has been submitted
  once, so the page does not complain about fields that have not been filled in yet.
- **The browser's own validation is switched off** with `novalidate`. Left on, it fires
  first on the email field, shows a bubble that cannot be styled or read consistently by
  assistive software, and stops before it reaches the password field at all.
- **The address survives a rejected attempt and the password does not**, so a mistyped
  password does not mean retyping both, and a revealed password is re-hidden.
