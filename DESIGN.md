# Kugg dashboard

## Overview

Kugg is an operational dashboard. A waiting question, its owner and the next available action should be easier to find than implementation metadata. Keep Jobs useful for scanning many boards and Boards useful for following a single workflow.

## Owner approval

1. **Show the starting point.** Use the owner's screenshot or capture the affected flow.
   When the owner names a reference, show the matching screen from that version and
   check how it works. Identify the task, the obstacle and any missing Kugg data.
   If evidence is missing, ask for it and pause.
2. **Ask before designing.** Agree on what to preview, including any proposed removal.
   Keep the preview separate from the product. Show screenshots of the proposed
   result alongside the current view. For interactions, show the states before and
   after the action. Explain any differences from the reference.
3. **Wait for an explicit yes.** Implement only the screens, wording and behaviour
   the owner approved. Reuse an already approved screenshot for the same scope.
   If a new decision arises, stop and show the difference before proceeding.

## UI and UX review

Use Impeccable to critique the preview before asking for approval. Repeat the
review in a browser against the approved screenshots before reporting completion.

- **Purpose.** Walk through a real task from entry to outcome. What can someone
  learn, decide or do here? Flag duplicate destinations, vague links and controls
  that expose internal details without helping the task. For diagnostics, check
  whether someone can identify the problem, its cause and the next step on the page.
- **Visual hierarchy.** Compare like-for-like screenshots at desktop and 390 px.
  Check what draws attention first, text size, contrast, spacing, alignment,
  wrapping and the reachability of primary actions with realistic long content.
- **Interaction.** Verify that labels predict outcomes. Use keyboard and touch,
  check focus and accessible names, and follow cancellation, recovery and return
  navigation. Confirm that choices and unfinished work survive refreshes of live data.
- **Trust.** Exercise populated, loading, empty, stale and failed states where
  applicable. Check that the view distinguishes missing data from a healthy result
  and that recovery works when data arrives.

Share before and after screenshots, the task exercised, concrete findings and any
untested states. Flag discrepancies with the approved result and their impact.
Keep unresolved issues visible even when automated tests pass.

## Contextual help

Always put Kugg's existing `?` link beside the heading of a panel, metric or
control whose meaning or use needs explanation. Include it in the preview.
Use `handbookHelp` with a descriptive accessible name and a direct link to the
relevant handbook section. Keep essential information and the next action
visible on the page. Explain what the user sees, how to use it, what the data
can establish and what to do when something goes wrong.

Verify the destination in a browser. The guide opens in a new tab with the
workspace scope. Check keyboard and touch access, and confirm the current
selection, scroll position and unsaved work are preserved.

## Colors

[theme.css](src/Kugg.Dashboard/Infrastructure/Web/theme.css) defines a dark and a light palette for the dashboard and handbook. [theme.js](src/Kugg.Dashboard/Infrastructure/Web/theme.js) follows the computer until the person chooses one in **Settings**. Write every colour as a token with a value in both palettes and check a change in both. Star Shift is always dark. Use `--bg` for the workspace, `--panel` for persistent controls, `--card` for work and `--sunken` for inset content. Use `--text` and `--muted` for reading. Use `--raised` for grouped lists. A card on a board has the same thin grey frame as every other card. Its background shows only state: neutral, tinted when it needs the person, red when it failed. A short strip shows the type. Pair status colors with words and icons. Colour says that something works, waits or failed. Never use it to decorate navigation. Needs you is `--need`: amber in dark, red-orange in light, where amber is too weak. Other warnings use `--warn`. Work in progress is `--busy` blue on Jobs and grey on a board card. A color that a board sets in its YAML belongs to the board, so keep it. Test text on actual tinted surfaces on desktop and mobile. Aim for at least 4.5 to 1 contrast for ordinary text.

## Typography

Follow [dashboard.css](src/Kugg.Dashboard/Infrastructure/Web/dashboard.css). Use the system type stack, 14 px for ordinary text and tabular digits for times and counts. Keep important descriptions legible. Reserve monospace for identifiers, paths and source. Keep a visible label when the user types into a field.

## Layout

- Give every destination in the main menu one silhouette in the colour of its label, with the label beside it when the menu is open. The harness logos and the Kugg mark are the only pictures with colours of their own. **New job** is the exception: a framed button above the first divider with a white tile, because it starts something and the others are places to go. The whole menu fits a 700 px high window. Mark the current page with a tinted row and a stronger label. Keep the focus outline for keyboard navigation. Keep the expand button, shortcuts and other controls monochrome.
- At desktop widths, show navigation labels when space permits and honor the saved preference. Never cover controls after resizing.
- Keep the selected object visible when a long inspector scrolls. A narrow editor uses a board selector above the work area.
- On phones, give long job titles and questions up to two lines. Keep the primary action and one time visible. Keep selected filters discoverable when secondary options are collapsed.

## Components

- Use the menu silhouettes for Jobs (checklist) and Boards (three columns). Reserve the briefcase for individual jobs. Use filled folders for workspaces and outlined folders for file groups.
- Share action SVGs from [dashboard-icons.js](src/Kugg.Dashboard/Infrastructure/Web/dashboard-icons.js) across the dashboard and guide. Use the control’s text color, including for destructive actions. Keep gradients out of button icons. Use a right arrow for forward navigation and a diagonal arrow for links that open a new tab.
- Every ordinary button is `.btn` with an icon and a label. Shape, border and size are always the same. Only colour and icon differ: `primary` does what the person came for, `danger` deletes or stops, and no tone means everything else. A page has one solid blue button, `--solid`, for its main action. The same action in a row, on a card or in a dialog stays tonal. Tabs, filters and icon-only controls keep their own form.
- End a dialog with **Cancel** and then the action, side by side to the right. The action names what happens (**Delete column**), never Yes or OK. Use `confirmAction` with `run`: the dialog stays open, locks both buttons and shows a spinner or the error. Lock any other button with `once`.
- **Delete** and **Remove** are always visible. Beside the other actions of the one thing a page shows, they are red `danger` buttons. On a card in a list they are quiet: no frame or red until the pointer or focus is on them. The confirmation carries the red button.
- Show agents, machines and harnesses as `.unit` cards: a picture that says what it is, its name, its state as a pill, its facts and then its actions. Put counts above them as plain text, never in boxes that look like the cards. Use `harnessLogo` wherever a harness is named.
- In a job conversation only the question that waits is amber. Its answer button is the solid blue one.
- Every list of choices is a plain `select`. [theme.css](src/Kugg.Dashboard/Infrastructure/Web/theme.css) gives it one shape, one chevron and one open list, in the dashboard and the guide. Never style one again where it is used; set only its width. A field for one line has the same height, `--field-h`. Names use the ordinary type; monospace is for identifiers and source.
- An icon is at least 16 px. Steps on a card use 18 px, and members of a step also show their names, because they often share an icon.
- Edit a text file with fields for what has a meaning of its own, the text beside a preview, and the whole file one click away. Changing a field rewrites only its own lines.
- When something cannot be deleted, say why, list what points at it and offer a button to each place.
- Show a job being worked on with `workStrip`: a turning ring, **Working** and the time agents have worked, without the waiting. Use it wherever a job in progress appears. The ring stands still in amber when the agent is silent. A card that waits without an agent has a dashed frame and a dashed row with a clock and the reason. Its row turns amber only when the person may need to act. Draw clocks empty and let `tick` fill them, so a moving clock never redraws the page.
- Motion means that something happens now or waits for the person: the ring, the soft pulse of the active step, the strong pulse of the frame of a card that needs an answer, and the breathing frame of a row in Jobs. The type strip never moves. Finished jobs stand still. The one exception is a map of how jobs move, in Route and **Settings › Overview**: dots show the direction, a button pauses them and reduced motion keeps them still. Nothing else moves by itself.
- Use the existing button, icon, confirmation, help and status patterns. Reuse the same action handlers from Jobs and Boards.
- Opening a job on the board focuses the card. Opening a conversation from Jobs should restore focus in the filtered list on return.
- Keep deletion or disconnection in the resource's management view. Explain the effect, support cancellation and preserve external resources. See [AGENTS.md](AGENTS.md).
- Honor reduced motion, keep keyboard focus visible, and announce a loss of live updates in text. Check the populated demo and an empty workspace, including 390 px and desktop widths.
