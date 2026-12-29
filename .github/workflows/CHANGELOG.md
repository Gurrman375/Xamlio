## Xamlio 1.0.41 — unpublished changes

### YouTube trailers and playback

- Reworked movie and series trailers around YouTube TV in an in-app WebView.
- Added automatic Watch as guest selection, optional YouTube sign-in, and saved profile selection for trailer playback.
- Added page-load-aware error detection for YouTube's unavailable-video overlay, including country and region restrictions.
- Added ordered TMDB trailer candidates with automatic fallback when a trailer is unavailable or navigation fails.
- Added separate YouTube video and audio playback through LibVLC with network caching and YouTube referrer handling.
- Removed the app-facing YoutubeExplode resolver path in favor of the Xbox-compatible trailer playback flow.
- Added trailer buffering indicators, visible failure messages, candidate diagnostics, and trailer-specific teardown behavior.
- Trailers do not save resume position, update watched state, synchronize playback, or trigger next-episode behavior.

### Playback and player stability

- Added safer player teardown, graphics recovery, WARP fallback, hardware-rendering defaults, subtitle recovery, and expanded playback diagnostics.
- Added HEVC playback capability support and increased the subtitle recovery memory threshold to 2 GB.
- Added optional memory-baseline reporting outside the player, including app and system memory-limit logging.
- Added volume controls, optional volume boost up to 200%, X/Y volume adjustment, and a fading volume indicator.

### Stream selection and episode navigation

- Added clearer stream capability labels for playable streams, streams that may have issues, external website links, and unsupported torrents.
- Added codec metadata propagation and YouTube trailer labeling with a blue status indicator.
- Added a View-button episode navigation menu to the stream-selection page with previous/next episode actions.
- Added B-button menu dismissal and safe navigation between episodes.
- Reused cached or resolved episode artwork in stream selection and episode navigation.
- Added TMDB episode-art fallback for missing addon thumbnails, including flattened overall-episode handling when TMDB season numbering differs from Stremio.

### Detail pages, library, and metadata

- Added title-logo artwork from MetaHub with title-text fallback when a logo is unavailable.
- Added Like and Love controls using the Stremio rating service, with filled and unfilled icon states.
- Added Add to library and Remove from library controls backed by Stremio library membership updates.
- Disabled rating and library actions for guests while showing sign-in guidance.
- Added trailer status and error messaging on detail pages.
- Added TMDB attribution artwork, notice, and terms link to Settings.

### Search and keyboard input

- Added a custom Xbox-style smart search keyboard with controller navigation, symbols, shift/caps-lock handling, delete, clear, space, search, and Microsoft keyboard fallback.
- Added debounced smart search suggestions inside the custom keyboard.
- Removed suggestions from the normal search bar while preserving them in the custom keyboard.
- Added a Settings switch to disable the smart keyboard and use the standard Xbox keyboard.
- Improved search-result scrolling beyond the initially visible titles.
- Fixed search D-pad navigation and moved thumbstick result navigation to XAML focus handling to prevent duplicate movement.

### Navigation, controller UI, and settings

- Replaced the system NavigationView with a custom navigation bar to remove the unwanted transparent pane.
- Added active-page indicators and preserved the main navigation order: Board, Library, Search, Calendar, Addons, and Settings.
- Added View-button handling for the stream episode menu and suppressed the unused system navigation pane elsewhere.
- Replaced Xbox button SVG references with packaged Xbox Series X PNG assets and enlarged/aligned the displayed controls.
- Kept X/Y/Menu action labels centered with their controller icons.
- Grouped Settings into account, playback, metadata, subtitle/audio, display, diagnostics, notifications, addons, and attribution sections.
- Improved Settings controller navigation and fixed duplicate D-pad movement.
- Added TMDB API-key guidance and a shortcut to obtain a key.

### MOTD, addons, and release reminders

- Added startup MOTD loading with remote GitHub JSON, cached/embedded fallback content, optional images, DEV-tag testing, and persistent dismissal.
- Added addon management for adding, filtering, configuring, removing, and replacing addons by domain.
- Kept repository defaults read-only and added an opt-in setting for modifying installed account addons.
- Added independent calendar and release-reminder enablement with clearer disabled-state messaging.

### Packaging

- Updated the package version to `1.0.41.0`.
