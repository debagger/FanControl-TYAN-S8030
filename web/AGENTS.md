# web — web interface (Vue 3 + Vite)

## Purpose

The only user interface: two screens — "Dashboard" with pinned metrics
and a regulation diagram, and "Details" with all sensors and the choice of what is shown on
the dashboard. Built into static files served by the service.

## Ownership

Owns the markup, UI state, and the client-side API contract.
Does not own the data format: the source of truth is the DTOs in `src/FanControl.Service/Program.cs`.

## Local Contracts

- Stack: Vue 3 (Composition API, `<script setup>`), TypeScript, Vite, Chart.js,
  `chartjs-plugin-zoom` 3.x. The zoom plugin is the only exception to the
  "zero dependencies" rule (a user decision); version 3.x does not require Hammer.js —
  gestures are recognized with native pointer events.
- The build is written to `../src/FanControl.Service/wwwroot` with `emptyOutDir: true`.
- **The page does not scroll.** The frame is a `100vh` grid with `overflow: hidden`; scrolling
  is allowed only inside panels (`.sensor-grid`, `.loop-list`). Target resolution —
  1920×1080; check: `document.documentElement.scrollHeight === window.innerHeight`.
- The dev server listens on `127.0.0.1:5173` (explicit IPv4: by default Vite listens only on `::1`,
  and then neither the proxy nor the browser via `127.0.0.1` reach it).
- **The file watcher does not fire in this environment.** After editing `style.css` the dev server must be
  restarted, otherwise the browser gets the old CSS and edits "do not apply".
- Dashboard pins are stored in `settings.json` under the `ui.dashboardPins` node (sensor names
  without parentheses). The service does not parse the `ui` node, so the UI can extend it without
  server-side changes. The change is saved immediately via `PUT /api/settings`.
- Sensor names arrive as `CPU_Tctl_Value(1.0.32)`; the UI uses
  `baseName()`, and labels are cleaned by `pretty()`.
- The manual slider is shown only for channels without auto-regulation: for auto the channel
  is controlled by the loop, and a write would be rejected by the server.
- Polling — once every 2 s. More often makes no sense: the service refreshes the sensor snapshot once per tick.
- **History loading is three-phase**, the source of truth is the service (`GET /api/history`),
  not the tab: closing the tab, reloading the page, and switching browsers no longer erase
  observations. The old key `fancontrol.history.v1` is removed at startup.
  1. Initial request: window ~1 minute, without the `sensors=` filter — only
     "id ↔ name" metadata from the store registry is needed; points are discarded.
  2. Main load: window **24 h** (the storage depth on the service), granularity
     `max(10, periodSeconds)` — at a loop period of 10 s or less this is raw resolution,
     at a slower loop the server aggregates (the grid does not remain leaky),
     `sensors=` filter by id of **temperature** pinned sensors (only temperatures on the
     chart; if there are no temperature pins — id of all pinned,
     a limited set instead of all 51 sensors).
  3. Tail: a full repeat request of the same window every **30 s**, only while the tab
     is visible. Triggers for an immediate re-request: `visibilitychange` (return to
     the tab), recovery after a polling error, changing pinned sensors.
     Parallel runs are collapsed by one flag (`historyInFlight`) — at startup the
     tail branch and `onMounted` do not duplicate requests.
- **Zoom and panning** (`chartjs-plugin-zoom`): wheel, pinch, range selection
  with Shift, panning along X. Limits are **numeric**, from the range
  of loaded points, updated on every repeat request; `'original'`
  was rejected by a browser check: it pins the follow window, and moving
  beyond an hour becomes impossible.
- **Follow mode**: the window `[now − W, now]` slides right along with new data
  (W = 1 h by default). The sliding window is set through the plugin's programmatic API
  (`chart.zoomScale`), not by writing `scale.options.min/max` directly: after the first
  gesture the plugin pins the bounds in its own state and on the next update
  would overwrite the manual ones. A user gesture (wheel or drag with a 4 px threshold)
  turns off follow and shows the **"To now"** button; a click returns
  follow with the last window width. A frozen window survives tail
  re-requests (confirmed by a live check).
- The grid is built **only on grain-aligned moments**: the response bounds
  (`from`/`to`) are used only as the window bounds and are aligned to the grain
  (`ceil`/`floor`) — the server string has no milliseconds, the client ISO string has
  milliseconds, and unaligned slots would never coincide with bucket boundaries.
  The grid step is the response's `intervalSeconds`. Missed slots are `null`: on them
  `spanGaps: false` draws a gap, the line does not stretch through the hole. The grid stops at
  the last **closed** bucket: the API returns only closed ones, the open bucket's
  slot is always `null`, and the live point after it would remain isolated
  (`pointRadius: 0` — invisible).
- The X axis is **linear, in epoch-ms** (`LinearScale`, `ticks.callback` → HH:MM): a real-time
  scale without a Chart.js date adapter. The observer on `series` is **without
  `deep`**: the computed property returns a new array, deep traversal of tens of
  thousands of points every 2 s is not needed.
- The last point of the line is the **live point** from the current `/api/sensors`
  snapshot (instantaneous value, x = poll moment). When a bucket closes the service returns
  the mean over the grain — a small "jump" is correct and indistinguishable from noise.
- The id of a newly pinned sensor is taken from the live `/api/sensors`
  snapshot (polling every 2 s carries `id`): the initial metadata map covers only what was in the history
  window, and a pin added later is labeled without a repeated initial request.
- **The "Events" tab (`SelView`)** — the BMC event log from service memory: summary
  (`/api/sel/info`) and table (`/api/sel/entries`) in one request, KCS does not participate in the
  request. The table columns mirror the AIDA64 report: №, BMC time, source (generator:
  "BMC" or hexadecimal), sensor, event type, description (decoded), event
  data raw. While the service fills the journal cache, the tab shows the indicator
  "Filling journal… N of M" and repeats the request every 5 s. Rows — newest on top,
  rendering is limited to 300 ("Show more" +300). Records from the era of unset BMC clocks
  are marked `*` (time unreliable). "Refresh" — an immediate re-read from
  memory (without KCS and confirmation). The tab state lives only while the component
  is mounted, but no repeated KCS traversal is required: the journal is stored in the service
  (see `FanControl.Service/AGENTS.md`).
- **Performance at 10 s granularity** (measured on the built bundle, ring buffer ~13 h of data,
  4 series; at the full 24 h expectations scale ×~1.9):
  server response — 3.6 ms to first byte, 10.5 ms fully, 349 KB (the baseline with
  60 s granularity — 4.6 ms, 79 KB); rebuilding the grid from 34 556 points — 3.1 ms;
  not a single long task (>50 ms) during 10 s of idle (live updates + tail),
  during 3 s of continuous zoom and 30 cursor hovers; heap — 34 MB. The ladder
  of optimizations (grid memoization, slice by visible range, `parsing: false`,
  live-point rate limiting, decimation) **was not needed**.

## Local Contracts — screens

| Screen | Content |
|---|---|
| `DashboardView` | KPI from pins, chart for pinned temperatures (all pinned temperatures, no silent cutoff), regulation diagram, fans, hottest sensors |
| `DetailsView` | all sensors by group + selection stars for the dashboard |
| `SelView` | BMC event log (SEL): summary + record table (number, time, sensor, event, data) |

There is no settings screen as such: they live in the `FanSettingsDialog` modal.

- The manual/auto switch is in the fans table (`FanPanel`, "Control" column).
  Enabling auto **without configured sources** opens a dialog: there is nothing to regulate by.
  If sources already exist, the mode switches immediately, without a dialog.
- Switching to manual mode pins the current duty: the loop does not touch such channels,
  and without an explicit write the fan would remain at an unknown setpoint.
- The gear in the loop card header (`RegulationPanel`) opens the same dialog.
- **Channel probe** — a button in the settings dialog: the service sets 100 %, then 30 %,
  compares RPM and marks the channel "controlled / not controlled / no fan".
  It takes ~20 s, so only manually and only in manual mode (in auto the loop overrides
  the setpoint). The result is saved in settings and shown as a label in the fans table.
- A channel marked "not controlled" or "no fan" **does not let itself be enabled**:
  the mode switch is disabled, there is no slider, only the reason. Controlling something
  that does not respond to PWM is deceiving the user.
- The capability chip is a **re-probe button**: after replacing a fan the user
  needs an entry into the dialog, and the switch is already disabled. Every row has a gear.
- Settings are re-read every 10 s: the startup auto-probe changes capabilities,
  and labels must update without a page reload.
- The manual duty from the slider **is saved in settings** together with the write to BMC:
  otherwise after a page reload the slider would show one thing and the fan would hold another.
- The poll period is not editable in the UI: it is a service-level setting, the value
  is stored in `settings.json` (`periodSeconds`, default 2 s).

`RegulationPanel` — loop cards **in two columns**: up to six in three rows at
1920×1080, the "Hottest" panel stays on screen. The card is compact: a header
with name and duty, a "Regulated by" block (a line of numbers + a personal scale for each
sensor), a duty bar and one line of loop parameters.

**Temperature scales are per-sensor.** A loop has several sources bound to it,
each with its own threshold and hysteresis zone: on one scale they merge into a picket
fence of ticks, and it is impossible to tell from it which sensor is approaching its threshold and which is far
from it. Therefore each source has its own bar: track, threshold tick, `bandC` zone,
and a marker for the current value.

The domain of one loop's scales is shared — `DOMAIN_MIN..criticalC`: sensors remain comparable
to each other, what differs is their threshold and marker position. Domain bounds are labeled
once under the whole list (`.gauge-axis`), not on each bar: the domain is one, and
repeating it on each scale only multiplies noise. Sensor numbers (value, threshold, "above/below")
sit in the line above its scale — there is nowhere to duplicate them on the scale itself, width is more expensive.

`RegulationPanel` — a visual diagram of the loop: a duty bar with a target mark,
a "Regulated by" block with a list of sources (sensor name, current value, threshold,
"above/below" state and a personal scale), a summary (target, RPM) and the loop's settings caption. Sensor names are
mandatory: without them it is unclear which exact parameter the
regulation follows. Data comes from `/api/status` (`dutyPercent`, `targetPercent`) and `/api/settings`.

`FanSettingsDialog` works with a copy of one channel: "Cancel" returns the saved
state. Saving sends the whole document via `PUT /api/settings`.

## Work Guidance

- Files: `App.vue` — frame and data, `components/DashboardView.vue`, `DetailsView.vue`,
  `FanSettingsDialog.vue`, `RegulationPanel.vue`, `FanPanel.vue`, `TrendChart.vue`,
  `SelView.vue`, `lib/format.ts`, `api.ts`, `types.ts`.
- Do not read reactive state inside a `computed` if a `watch` on that
  `computed` writes it: Vue gets a recursive update. Keep previous values outside
  reactivity (`Map`).
- Make the settings copy by serialization, not `structuredClone`: settings arrive
  as Vue reactive proxies, and `structuredClone` on them fails with `DataCloneError`.
- The dialog checks one channel and keeps "Save" disabled until the error text
  disappears: a silently disabled button is the worst hint option.
- Add new dashboard blocks only if they do not push the others off the screen.
- UI text is bilingual: English is the fallback language, Russian is selectable in the UI; all strings live in `web/src/lib/i18n.ts`.

## Verification

```powershell
cd web
npm install
npm run typecheck        # vue-tsc --noEmit
npm run build            # result in src/FanControl.Service/wwwroot
```

Visual check: open `http://127.0.0.1:5080` at a 1920×1080 window and make sure
`scrollHeight === innerHeight` on both screens.

## Child DOX Index

No child documents.