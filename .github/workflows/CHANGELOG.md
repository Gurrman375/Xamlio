## GitHub preview — 2026-12-12

### Playback memory and diagnostics

- Added the Xbox `hevcPlayback` capability and expanded video-player memory diagnostics for supported builds, including the observed approximately 3.3 GB app memory limit.
- Kept hardware rendering as the default while retaining WARP/software fallback and graphics-memory recovery paths.
- Increased the subtitle recovery memory threshold to 2 GB and added clearer subtitle recovery status messages.
- Added an optional setting to display baseline memory usage outside the player and log the measured app and system limits.

### Episode artwork and stream selection

- Added TMDB episode-art fallback for addons that provide no usable thumbnail.
- Added a flattened overall-episode fallback for shows whose TMDB seasons do not match Stremio season numbering.
- Cached resolved TMDB thumbnails by show and overall episode number.
- Passed the resolved or cached episode thumbnail into the stream selector instead of reverting to the original missing addon thumbnail.
- Added logging for thumbnail failures, TMDB catalog fallback, cached image use, and stream-preview image selection.

### MOTD and testing

- Updated MOTD loading to use the raw GitHub-hosted JSON source and support DEV-tagged GitHub test announcements.
- Added a new GitHub-preview MOTD graphic showing the Xamlio icon beside expanded RAM capacity.

### MOTD and startup experience

- Added startup MOTD loading before the interactive shell is available.
- Added remote MOTD loading with cached and embedded offline fallbacks.
- Added support for MOTD titles, text, and optional images.
- Added a modal MOTD popup that requires pressing A on Dismiss.
- Added MOTD dismissal persistence by message ID.
- Added a packaged MOTD example and artwork asset for offline testing.

### Addon management

- Added a dedicated Addons page for adding, filtering, configuring, and removing addons.
- Added addon category filtering for catalogs, metadata, streams, subtitles, and other resources.
- Added configurable-addon detection from manifest behavior hints and a Configure action.
- Separated Configure and Remove actions so addons without configuration pages can still be removed.
- Kept repository default addons read-only.
- Added protection for account-provided addons, with an opt-in setting for modifying installed addons.
- Added addon replacement by matching the addon domain and disabling the replaced installed entry.
- Added addon logo handling for raster and SVG sources, including the Absolute Cinema compatibility asset.
- Added addon logo diagnostics for source creation, successful loads, and image failures.
- Moved installed-addon modification control into Settings while removing duplicate addon management controls from Settings.

### Player stability and graphics

- Replaced the LibVLC video surface integration with a Vortice-backed Direct3D 11 composition swap chain.
- Added explicit swap-chain detachment, device flushing, and surface cleanup during navigation and disposal.
- Added swap-chain recreation and WARP fallback when graphics updates or device operations fail.
- Added graphics-device, swap-chain, and local/non-local video-memory diagnostics.
- Added high graphics-memory detection and recovery logging.
- Added a playback policy that uses software decoding/WARP for HEVC streams and hardware decoding for other streams when available.
- Added HDR suppression when graphics memory is under pressure.
- Added codec hints from stream metadata and filenames to guide the decoding policy.
- Added safer EOF handling with callback logging, duplicate-completion protection, and bounded watch-state/next-episode requests.
- Added clean return behavior after playback completion when no next episode is available.
- Added managed-memory collection and additional player lifecycle diagnostics after playback disposal.

### Audio and player controls

- Added an in-player volume button and slider.
- Added an optional setting to raise volume above 100%, up to 200%, with an audio clipping/distortion warning.
- Added X/Y controller volume adjustments in 5% steps.
- Added a fading on-screen volume indicator.
- Kept volume controls disabled while audio passthrough is active.

### Stream selection and navigation

- Added stream capability labels for streams that work well with the player, may have playback issues, open an external website, or are not playable torrents.
- Added direct-link and external-link detection so WatchHub-style website links are identified separately from video streams.
- Added codec metadata propagation from stream selection into playback.
- Moved Search after Library and before Calendar in the main navigation.
- Added the Addons page to the main navigation.

### Settings and controller navigation

- Grouped Settings into account, playback, metadata, subtitles and audio, display, diagnostics, notifications, and addon categories.
- Updated Settings controller navigation to follow the visual control order one item at a time.
- Suppressed duplicate XAML gamepad navigation and added D-pad input debouncing.
- Added settings for volume boost and installed-addon modification.
- Kept memory diagnostics and test-notification controls grouped under diagnostics and notifications.
