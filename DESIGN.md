# Kugg dashboard

## Overview

Kugg is an operational dashboard. A waiting question, its owner and the next available action should be easier to find than implementation metadata. Keep Jobs useful for scanning many boards and Boards useful for following a single workflow.

## Colors

[theme.css](src/Kugg.Dashboard/Infrastructure/Web/theme.css) defines the dark palette for the dashboard and handbook. Use `--bg` for the workspace, `--panel` for persistent controls, `--card` for work and `--sunken` for inset content. Use `--text` and `--muted` for reading. Pair status colors with words and icons. Test text on actual tinted surfaces on desktop and mobile. Aim for at least 4.5 to 1 contrast for ordinary text.

## Typography

Follow [dashboard.css](src/Kugg.Dashboard/Infrastructure/Web/dashboard.css). Use the system type stack, 14 px for ordinary text and tabular digits for times and counts. Keep important descriptions legible. Reserve monospace for identifiers, paths and source. Keep a visible label when the user types into a field.

## Layout

- Use the two-tone icons only for destinations in the main menu. Mark the current page with a tinted row and a stronger label. Keep the focus outline for keyboard navigation. Keep the expand button, shortcuts and other controls monochrome.
- At desktop widths, show navigation labels when space permits and honor the saved preference. Never cover controls after resizing.
- Keep the selected object visible when a long inspector scrolls. A narrow editor uses a board selector above the work area.
- On phones, give long job titles and questions up to two lines. Keep the primary action and one time visible. Keep selected filters discoverable when secondary options are collapsed.

## Components

- Use the menu silhouettes for Jobs (checklist) and Boards (three columns). Reserve the briefcase for individual jobs. Use filled folders for workspaces and outlined folders for file groups.
- Share action SVGs from [dashboard-icons.js](src/Kugg.Dashboard/Infrastructure/Web/dashboard-icons.js) across the dashboard and guide. Use the control’s text color, including for destructive actions. Keep gradients out of button icons. Use a right arrow for forward navigation and a diagonal arrow for links that open a new tab.
- Use the existing button, icon, confirmation, help and status patterns. Reuse the same action handlers from Jobs and Boards.
- Opening a job on the board focuses the card. Opening a conversation from Jobs should restore focus in the filtered list on return.
- Keep deletion or disconnection in the resource's management view. Explain the effect, support cancellation and preserve external resources. See [AGENTS.md](AGENTS.md).
- Honor reduced motion, keep keyboard focus visible, and announce a loss of live updates in text. Check the populated demo and an empty workspace, including 390 px and desktop widths.
