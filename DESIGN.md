---
name: Jc.Visual Review Workbench
description: A focused local screenshot-review surface for developers.
colors:
  paper: "#f5f6f4"
  surface: "#ffffff"
  ink: "#202e2b"
  muted: "#52645d"
  line: "#ccd5d0"
  action: "#086657"
  action-hover: "#064f44"
  warning: "#825000"
  danger: "#b12b35"
  focus: "#005cd6"
  sidebar: "#edf1ed"
  selected-navigation: "#d5e5dc"
  selected-snapshot: "#dceae2"
  control-hover: "#e4efea"
  stage: "#202a29"
  stage-text: "#ecf3ef"
  stage-muted: "#c4d2cc"
  checker: "#e3e8e4"
  notice: "#e0eee7"
  notice-border: "#a7c9b9"
  code: "#e9eee9"
typography:
  body:
    fontFamily: 'system-ui, -apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif'
    fontSize: "15px"
    lineHeight: 1.5
  headline:
    fontSize: "29px"
    fontWeight: 700
    lineHeight: 1.2
    letterSpacing: "-0.02em"
  title:
    fontSize: "17px"
    fontWeight: 700
    lineHeight: 1.3
  label:
    fontSize: "13px"
  code:
    fontFamily: "ui-monospace, SFMono-Regular, Consolas, monospace"
    fontSize: "12px"
rounded:
  compact: "4px"
  control: "6px"
spacing:
  small: "8px"
  medium: "12px"
  section: "16px"
  large: "24px"
  main: "32px"
components:
  button-primary:
    backgroundColor: "{colors.action}"
    textColor: "{colors.surface}"
    rounded: "{rounded.control}"
    padding: "10px 18px"
  button-primary-hover:
    backgroundColor: "{colors.action-hover}"
  control:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.ink}"
    rounded: "{rounded.control}"
    padding: "8px 11px"
  control-hover:
    backgroundColor: "{colors.control-hover}"
  status:
    rounded: "{rounded.compact}"
    padding: "3px 9px"
  comparison-stage:
    backgroundColor: "{colors.stage}"
    textColor: "{colors.stage-text}"
    rounded: "{rounded.control}"
    padding: "16px"
---

# Design System: Jc.Visual Review Workbench

## Overview

A focused developer review workbench with a light neutral canvas, deep teal actions, persistent catalogue navigation and a dark image-comparison stage. Dense, readable lists leave space for screenshot inspection. Existing product screenshots are the visual content; the interface uses no decorative imagery or animation.

**Key Characteristics:**
- Light controls around a dark comparison stage.
- Compact navigation, readable metadata and large image previews.
- Explicit selection, status text and visible keyboard focus.

## Colors

### Primary

Deep teal (`action`) marks links, matched status and the approval action; its darker hover variant reinforces the primary button. Blue (`focus`) identifies keyboard focus independently of approval or status.

### Neutral

`paper` forms the page canvas; `surface` supports controls and the header. `sidebar`, `line`, `ink` and `muted` establish navigation, dividers and text hierarchy. Selected navigation and snapshots use their respective pale green fills. `stage`, `stage-text` and `stage-muted` isolate comparison imagery; white and `checker` form the transparency checkerboard. `notice` and `notice-border` frame feedback; `code` backs structured identity details.

### Status

Amber (`warning`) marks changed and new snapshots; red (`danger`) marks errors. Status wording accompanies color.

## Typography

System sans serves controls, headings and metadata. Monospace serves inline command/code content and JSON identity details. The headline, title, body and label roles use the frontmatter sizes; compact badges and secondary run text use (12px). The brand uses (23px, weight 750); approval and selected navigation use weight (650). Metrics use tabular numerals. Paragraphs have a maximum reading width of (75ch).

## Layout

The desktop shell pairs a catalogue column (270px) with a flexible main area, whose padding is (32px) and maximum width is (1800px). The workbench pairs a snapshot list (230px) with the inspector. Toolbars wrap and image stages scroll when necessary.

At widths up to (1050px), catalogue and snapshot columns narrow to (220px) and (175px), main padding becomes (24px), and paired images stack vertically. At widths up to (700px), catalogue, snapshot list and inspector stack; projects scroll horizontally, runs have a scrollable height limit (190px), snapshots a limit (240px), approval fields stack, and the headline becomes (25px). Main padding becomes (22px 18px).

## Elevation & Depth

Surfaces are flat: no shadows. Background tones, thin dividers and the dark stage separate regions. Interaction changes color immediately; the stylesheet defines no animation or transitions.

## Shapes

Controls, notices and the comparison stage use gently rounded corners (`control`); statuses and catalogue selections use tighter corners (`compact`). Controls and separators use single-pixel borders. Images retain their native rectangular geometry.

## Components

- **Buttons:** white bordered controls, with a teal filled approval action. Standard hover uses `control-hover`; approval hover uses `action-hover`. Disabled buttons use opacity (0.55).
- **Inputs and selects:** inherit system typography, use the control shape and padding, and keep muted labels visible. Checkboxes measure (18px) and use the action accent.
- **Keyboard focus:** focus-visible outlines measure (3px), offset by (3px). A skip link becomes visible on focus.
- **Navigation:** full-width text buttons with wrapping identifiers; current project/run selections use a pale green fill and heavier text. Snapshot rows combine an independent approval checkbox with a comparison selector.
- **Statuses and notices:** compact bordered text badges communicate snapshot state; the live status notice preserves line breaks.
- **Comparison stage:** dark, padded and scrollable, with captioned images and a transparency checkerboard. Fit mode constrains image width; actual-size views permit overflow. Overlay mode positions candidate imagery over the baseline and exposes an opacity slider.
- **Structured details:** disclosure panels hold identity/policy JSON and baseline approval history, keeping technical context available without crowding the image stage.

## Do's and Don'ts

- **Do** retain visible text for statuses and labels for controls.
- **Do** use the shared focus outline for keyboard interaction.
- **Do** preserve scrolling and wrapping for long identifiers and large images.
- **Don't** use monospace for ordinary controls or body text.
- **Don't** introduce decorative imagery or animation into this workbench.
