# CrestronHomeDevTools 1.34.0

Add a typed Crestron Home Web API client and explicit room/media control commands.

- List rooms and media rooms, select a source, set power, set percentage volume, mute and unmute.
- Use an authenticated processor session or a separately saved Home Web API token. The Home Web API session uses pinned HTTPS, independent authentication and its documented response envelopes.
- Renew expired read sessions once and avoid automatic control-command replay. Report only confirmed command acceptance, with room-state readback available.
- Add `home-api` console commands and a named encrypted `HomeApi` token purpose.

Validated live with processor-session authentication on Home 4.013.0179 Early Access (room reads and V2 session retained after Home API logout) and Home 4.012.0194 Official (source selection and Room Off with preserved room state). Dedicated-token authentication and optional volume/mute controls are covered by offline protocol tests.

See the [Home Web API guide](https://github.com/oznetmaster/CrestronHomeDevTools/blob/main/docs/HomeWebApi.md).
