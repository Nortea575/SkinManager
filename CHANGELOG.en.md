# Changelog

## 3.4.2 · 2026-12-26

- Fixed a Codex compatibility issue that left wallpaper visible only in the sidebar. The conversation and summary panels now show the wallpaper again.
- The gradient and background below the composer follow the skin's transparency while messages and the composer keep their original positions.
- SkinManager now recognizes more workspace and composer layouts across Codex versions. Reapply your existing skin after upgrading.

## 3.4.1 · 2026-12-20

- DeepSeek Harness and Claude Desktop now share a card layout in Extensions. Client versions, running status and instructions are easier to find, with errors shown separately.
- Extensions and the application target selector use native app icons when available. With Claude extension 1.5.1, you can also see whether background loading is enabled.
- The bundled DeepSeek Harness extension has been updated to 1.3.0. You can still install and update the Claude extension separately.

## 3.4.0 · 2026-12-16

- Opening Extensions now checks GitHub for new extensions and updates. Refresh the catalog at any time. Offline, you can still see the last successful catalog and installed extensions.
- Compatible extensions can add new application targets without a SkinManager update or skin conversion. Install, update or remove each extension independently. Switching targets keeps their skin, transparency and volume settings separate.
- To install the DeepSeek Harness extension manually, copy the package path from its card, paste it into the Harness plugin manager, install and enable the plugin, then check again in SkinManager. If you already have 1.1.0, you can keep it.

## 3.3.3 · 2026-12-16

- When a file is busy during a DeepSeek Harness extension install or update, SkinManager retries once if the desktop profile is unchanged. If an existing plugin needs uncached dependencies, you can allow Harness to fetch them and retry.
- Extensions now shows recognized error codes and steps to resolve common failures. An interrupted installation keeps packages already referenced by the desktop profile.
- SkinManager still includes extension 1.1.0. If you already have it, only SkinManager needs updating.

## 3.3.2 · 2026-12-16

- Select DeepSeek Harness to preview its home and conversation views offline. The preview follows light and dark mode, sidebar visibility, transparency and color edits.
- SkinManager includes DeepSeek Harness extension 1.1.0. If you have 1.0.0, quit Harness from the system tray and choose **Update extension** in **Extensions**. Future extension updates can refresh the layout. Existing skins work without conversion.
- Fixed blank color pickers in the skin information panel and blank wallpaper performance prompts. The progress indicator now consistently shows the verification step after downloading an extension.

## 3.3.0 · 2026-12-15

- Open Extensions to install, update or remove the DeepSeek Harness desktop extension. The initial package ships with SkinManager. You can check for extension updates separately.
- Choose a target. Codex and DeepSeek Harness share one library, with separate skin, appearance and transparency controls. Existing Skin V1 and V2 packages work without conversion.
- Launch Harness once to initialize its desktop profile. Quit Harness from the system tray when installing, updating or removing the extension. SkinManager continues after Harness exits. Skins apply to the main workspace. The sign-in window keeps its native appearance.

## 3.2.1 · 2026-12-15

- Fixed an issue that kept memory use high in both SkinManager and its background agent after applying a video skin or a large background image. The fix also applies when SkinManager restores your last skin at startup.
- Existing skins work without conversion. Videos and separate soundtracks retain their original quality. Reapply your skin after upgrading. For a manual portable update, extract the entire ZIP and keep your existing `skin` and `data` folders.

## 3.2.0 · 2026-12-15

- Submit MP4 and WebM skins from **Submit local skin** in Skin Market, the current skin’s **More** menu, or the shortcut after saving. Covers and separate soundtracks are included in the ZIP.
- Preview video and listen to music locally before submitting. Replacing the ZIP keeps your draft and minimum version. Upload starts only when you submit the form.
- Skin Market sets the minimum version to 2.4.0 for silent video, 3.0.0 for embedded audio, or 3.1.0 for a separate soundtrack. Authors can specify a higher version.
- Video previews start muted. When you enable sound, a separate soundtrack keeps playing across video loops. Downloads include the full video and audio.

## 3.1.0 · 2026-12-15

- Wallpaper scans now show only projects explicitly rated Everyone by default. Include unrated or restricted projects separately for the current import window.
- Preview local artwork and animations before rendering a scene or web wallpaper. Hide selected Scene layers, such as a clock or text, without editing the original project. Still backgrounds now fill larger windows by default.
- Loop a full soundtrack independently when rendering or trimming a video. The music keeps playing when the video restarts. Skins with separate audio require SkinManager 3.1.0 or later.
- Browse the library in a grid, filter skins and move multiple selections to a folder. Preview options are grouped by task. Video covers no longer have a play icon.
- Use Submit local skin in Skin Market or open More on the current skin to attach its ZIP to the submission form. Review the form before submitting.

## 3.0.0 · 2026-12-14

- Import Wallpaper Engine scenes, web wallpapers, and videos into the skin library. Rendering uses your running Wallpaper Engine instance first. You can also select WebWallGL. Only run scripts from projects you trust.
- Export PNG or MP4 at up to 4K and 120 fps. You can dismiss future performance warnings. Include local project audio or choose a soundtrack and control playback volume from the system tray.
- Imports generate covers and light and dark palettes from the background. Select a swatch in Skin information to edit a color. Overwriting a previous import keeps its ID and folder.
- Open the support page inside SkinManager from the title bar or Suggestions.

## 2.5.0 · 2026-12-14

- Updated the home and conversation layouts in the library, editor, and full-screen preview. Skins now target the title bar, project list, composer, and messages in the updated Codex desktop app for Windows.
- Fixed conversations picking up home screen styles when multiple pages were open. Backgrounds, corner radii, opacity, and blur now apply to the intended areas in the composer and messages.
- Market previews support both the current and previous layouts. Reapply your skin once after upgrading. No conversion is needed.

## 2.4.0 · 2026-12-14

- Create local skins with MP4 (H.264) or WebM (VP8 or VP9) videos. Backgrounds loop silently and support position, brightness, and opacity adjustments. The limit is 32 MB per file. The skin market does not yet accept video packages.
- Select **Wallpaper Engine** next to **Skin Market** to scan your Steam libraries or a folder of your choice. SkinManager reads each project's project.json file.
- Find and organize recognized wallpapers in custom folders on the new **Wallpaper Engine** tab. Organizing them leaves the original files in place. Wallpaper Engine projects cannot yet be applied to Codex.

## 2.3.0 · 2026-12-11

- The skin market marks matching local versions as **Installed** in grid, list, and detail views. Installing or removing a skin updates the current page.
- Reopening an idle market window returns to the same page. The market pauses rendering while hidden.
- Setup can upgrade an existing installation in place, keeping its installation folder, skin library, and preferences.

## 2.2.0 · 2026-12-11

- Open the skin market in SkinManager to browse the website in list or grid view, read pinned announcements, submit skins, and send feedback. The market and Personal Center share one sign-in.
- Select **Download and install** to add a skin to the local library. If you need to sign in, SkinManager resumes the installation afterward.
- Select **Preview in SkinManager** on a market detail page to see the skin and its animation in the desktop preview.
- After restoring your account session, SkinManager checks in automatically when the website setting is enabled. The desktop app and website share the same daily check-in record.

## 2.1.0 · 2026-12-08

- Open Personal Center from the main window or the skin market to use the website’s account center inside SkinManager. Both use the same sign-in.
- Browse and preview skins, then sign in when you download or update one. SkinManager resumes the selected download after sign-in and prompts you to sign in again if your session expires.

## 2.0.1 · 2026-12-07

- Opening a skin’s market details now keeps you signed in. Restarting SkinManager restores your sign-in while the website session is valid. Signing out clears the saved sign-in on this device.
- Large skins can finish downloading on slow connections. Once a transfer starts, it times out only after 90 consecutive seconds without new data. Downloads can still be canceled.
- Open the current preview full screen from the library or the editor. Press Esc or use the exit button to return to the same scene or continue editing your draft.
- The default layout puts Settings, the skin market, and the library’s create and import actions in direct reach. To use the compact 2.0.0 layout, change the menu layout under Settings → Appearance. Your selection is saved.

## 2.0.0 · 2026-12-07

- Organize skins in custom folders, move skins between folders, or search across the library. Deleting a folder returns its skins to Uncategorized.
- Find creation and import under Add. Settings, announcements, updates, and feedback share the App menu. Submitting from a skin opens the form with that skin selected.
- The local preview fits the same 1280 × 800 scene as the website at any window size. Component picking and background dragging follow the displayed scale.
- The library loads thumbnails for visible cards. An empty library starts without a preview browser, and connection polling pauses in the tray. The market now uses the new site's catalog, previews, and accounts.
- A portable Windows x64 ZIP is available. Its `skin` and `data` folders keep your library and settings alongside the app.

## 1.1.6 · 2026-11-30

- New skins use Skin v2. Create a single appearance or both, and switch between light and dark after applying a dual-appearance skin.
- Turn on closing to the system tray in General settings to switch the selected skin's appearance or restore the window from the tray.
- Open Announcements at the top of the app to read the latest notice from the website.
- Fixed ChatGPT assistant text and response components ignoring skin colors on the updated client.

## 1.1.5 · 2026-11-23

- Skin market cards and detail pages show how many times each skin has been downloaded.
- Feedback submitted from the app or website can include one PNG or JPEG screenshot or one TXT or LOG file up to 5 MiB.

## 1.1.5-beta.2 · 2026-11-21

- The skin market shows a confirmation when a submission succeeds.
- Upload instructions wrap so you can read them in full in narrower windows.
- The market skips malformed skin entries and keeps the rest of the catalog available.

## 1.1.5-beta.1 · 2026-11-21

- Fixed the chat area and right-hand panel covering the wallpaper after a Codex update.
- Select the input panel, sidebar, or a message in the preview to adjust its surface color, fill transparency, and corner radius live. Undo an entire slider drag in one step.
- See which styles a component inherits, apply edits to a particular appearance or view, and restore inherited values.
- Export a ZIP or open the market submission form after saving. SkinManager flags missing background images before submission.

Install over an existing version to keep your skin library and preferences. Reapply your skin after upgrading.

## 1.1.4 · 2026-11-14

- **GIF backgrounds**: Import, edit, preview, and export animated backgrounds while preserving the original GIF. Market covers remain static, and downloaded skins keep the animation.
- **Free-form color picker**: Adjust colors with a hue ring and saturation/brightness area, with HEX, RGB, and alpha support. Preview changes live, then confirm or cancel them.
- **Startup options**: Start SkinManager when signing in to Windows, and choose whether it starts the Codex debug build and applies the last selected skin.
- **Organized settings and UI languages**: Settings are grouped under General, Appearance, and Compatibility. Choose System, Simplified Chinese, or English for SkinManager; Codex's interface language is left unchanged.
- **Submit suggestions**: Sign in with a skin market account and choose Suggestions → Feedback in the app, or Feedback beside My submissions on the website. Emails include account details and the submission source; app submissions also include the SkinManager version. Replies go to the account email. Attachments are not supported.
- **Smoother editing**: Fine-editor preview refreshes are coalesced during continuous adjustments, then show the final value when the interaction ends.

Install over an existing version to keep the skin library and preferences. Reapply the skin after upgrading.

## 1.1.4-beta.2 · 2026-11-13

- **Settings layout**: Settings now uses horizontal General, Appearance, and Compatibility tabs, with related options grouped by purpose.
- **UI language selection**: Choose System, Simplified Chinese, or English for the skin library, editor, color picker, preview controls, market interactions, instance window, updates, history, and prompts. Changes apply immediately while preserving editor content. Market account pages retain the website's language; setup and uninstall are available in English and Simplified Chinese.
- **Removed the fixed Codex Simplified Chinese option**: SkinManager no longer changes Codex's language. It restores a language override from an older version only when that override is still managed by SkinManager.

Install over an existing version to keep the skin library, ordering, appearance, and startup settings.

## 1.1.4-beta.1 · 2026-11-12

- **GIF backgrounds**: Importing, saving, exporting, and previewing skins preserves the original animation data. Background images can also be viewed with animation.
- **Free-form color picker**: Replace the fixed palette with a hue ring and saturation/brightness area. Colors support HEX, RGB, and alpha values. Changes preview live, can be committed as a single undo step, or canceled while preserving existing colors and inheritance.
- **More responsive fine-editing previews**: Consecutive adjustments are coalesced into short refresh intervals, and the final value appears immediately when a gesture ends.
- **GIF skins on the market**: Submissions include the minimum manager version, market covers use static images, and downloaded packages retain animation.
- **Startup preferences**: Start the manager when signing in to Windows, and choose whether to start the debug build and apply the last selected skin. Manually opening the manager restores the selection only.
- **Combined compatibility checks**: Magpie launch details and Codex configuration status appear in one area with a shared check entry point.
- **Support author panel**: Adds a GitHub star invitation and repository link.

## 1.1.3 · 2026-11-10

- **Settings in one place**: Manage Simplified Chinese compatibility, Magpie compatibility, and manager appearance in Settings while keeping existing compatibility choices.
- **Connect and apply at startup**: When exactly one eligible debug instance is available, the manager waits for the debugging connection and page to become ready before applying the skin. Choose an instance manually when several are available.
- **Preserve active connections**: Revalidate existing connections by process identity and listening address. A brief debugging endpoint outage no longer clears the connection; missing skin styles can be restored through the current session.
- **Drag to reorder skins**: Drag a skin card to change its position. Clicking to select and scrolling through the list remain available.
- **Consistent interface feedback**: Buttons, menus, panels, lists, and page transitions share consistent animations and follow the system animation setting.
- **Improved Magpie workflow**: Reuse the existing Codex model configuration. When a regular Codex instance is running, confirm switching to debug mode before the manager connects and applies a skin.
- **Unified Chinese and English fonts**: English and numbers use Space Grotesk; Chinese uses the included Noto Sans SC.
- **Market browsing updates**: Sort by recently updated or most liked, filter by tags, switch between grid and list views, and open a dedicated detail page with full descriptions and interaction counts. Covers and downloads remain in the market; preview skins from the local library after installation.
- **Market accounts and interactions**: Sign in to or register a website account in the manager, view and post comments, and like or unlike skins. Upload submissions from the local skin library or a ZIP file and see their review status.
- **Styled popup menus**: The More and Import menus use the manager's visual style and include hover, keyboard focus, disabled, and destructive-action states.
- **Day appearance**: Choose day or night mode in Settings. The choice applies immediately and is remembered separately from each skin's appearance.
- **One window entry for Codex instances**: Use Select window to view, locate, select, or exit Codex instances; the duplicate top-bar entry was removed.
- **Support author entry**: Open the support panel from beside the skin market, read the free-distribution notice, and visit the author's support page.
- **Collapse the preview after closing**: Releasing preview resources also collapses the placeholder area. Reopen it to continue viewing the current skin or editing draft.
- **Offline changelog history**: Switch to History in Version and updates to read release notes included with the app without a network connection.

Upgrade from 1.1.2 or 1.1.3 beta builds to keep the existing skin library, ordering, and compatibility settings. Reapply the skin after upgrading. Stable users do not need to enable the beta channel to check for this release. Market accounts use the website's existing sign-in, registration, and email confirmation flows; submissions and comments follow the site's review rules.

## 1.1.3-beta.1 · 2026-11-10

- **Settings page**: Manage Simplified Chinese and Magpie compatibility while retaining existing choices and connection status.
- **Connect and apply at startup**: When exactly one eligible debug instance is available, wait for the debugging connection before applying the selected skin. Select an instance manually when several are available.
- **Clearer waiting and results**: Show whether the manager is waiting for a debug connection, connected but waiting for the page, or finished applying. Keep the reason for an operation failure visible so it can be addressed before trying again.
- **Drag to reorder skins**: Use the order control in the skin library. The order is retained after restart, and newly imported skins are added to the end.
- **Collapse the preview after closing**: Release preview resources and collapse the placeholder area; reopen it to keep viewing a skin or editing a draft.
- **Offline changelog history**: Switch to History in Version and updates to read bundled release notes without a network connection.

This is a beta release. Install it over an existing version to keep the skin library and compatibility settings, then reapply the skin. Enable Receive beta updates in Version and updates to get later beta releases.

## 1.1.2 · 2026-11-09

- **Optional beta updates**: Enable Receive beta updates in Version and updates to check for both new beta and stable releases. Stable releases are the default. Disabling the beta channel does not downgrade the app; package verification and manual installation confirmation remain unchanged.
- **Refresh connection status after exit**: When Codex exits from the tray, the manager updates connection status and clears invalid targets so the main action can start the debug build again.
- **Recognize existing debug builds**: Verify IPv4 and IPv6 debugging connections against their actual listening addresses to avoid timeouts when another address on the same port is unresponsive.
- **Check instances before applying again**: Revalidate the target process and debugging address after reopening the manager or losing a connection. Exited targets no longer block startup and skin application, and a connection can be re-established after the old background agent exits.
- **Explain unavailable instances**: Distinguish debug launch arguments from an available debugging service to help identify an unready port or a listening-address ownership mismatch.

Install over an existing version to keep the skin library. Existing skin packages need no conversion. Reapply the skin after upgrading.

## 1.1.1 · 2026-11-08

- **Skin creation page**: Start from an image or solid background and adjust light and dark appearances, accent color, panel opacity, corner radius, and background brightness in one place. The name and Create button stay at the bottom; author information is optional.
- **Position the background directly**: Enable Adjust background position and drag the image in the preview. Position is saved with the skin. Image and position adjustments support undo and redo, and thumbnails use the same positioning as the preview.
- **Create a copy from an existing skin**: Choose More → Create based on this skin to reuse its image, author information, and styles. The copy gets a separate ID and leaves the original intact.
- **Dedicated fine editor**: Edit base colors, backgrounds, component properties, interaction states, light and dark variants, and page scenarios. Restore inherited values while keeping component-specific overrides when changing the overall palette.
- **Consistent draft opacity and saved results**: Edits use the skin's own default opacity. Manual apply opacity in the manager is temporarily unavailable while editing and returns after the editor closes.
- **Codex Simplified Chinese option**: Fix Codex's native interface to Simplified Chinese from compatibility settings. Save this choice independently from skins. When disabled, restore the previous language only if it is still managed by the app, preserving a language choice changed by the user later.
- **Compatibility options listed separately**: Show Simplified Chinese and Magpie launch settings with separate descriptions, actions, and statuses for saved-but-pending, active, and failed states.

Install over an existing version to keep the skin library. Existing skin packages need no conversion. Codex language compatibility requires a connectable debug instance, and initial setup may refresh the page. The installer does not include skins; download them from the market or create and import your own.

## 1.1.0 · 2026-11-07

- **Simpler connection flow**: Apply a skin to an existing debug instance or start and apply when no Codex instance is running, using one main action. If a regular instance is still running, the manager asks you to handle it manually and does not close or restart it.
- **Clearer status**: Show connection state separately from skin-application results. When waiting is canceled, keep the last confirmed connection target and indicate that the result needs confirmation.
- **More room in the editor**: Expand the property area to show editing options beside the preview. Opacity applies to both the static preview and the next application; scenario, appearance, and sidebar changes affect the preview only.
- **Magpie checks**: View version, path, and running status, and manually start a verified program. Confirmed version v0.1.3237 does not pass debug arguments when it starts or reopens Codex itself; SkinManager-started Codex can still use Magpie gateway models. The manager does not change Magpie settings or take over its internal launch button. Behavior with other versions has not been verified.

Install over an existing version to keep the skin library. Reapply the skin with the main action after upgrading. The installer does not include skins.

## 1.0.2 · 2026-11-06

- Fixed cards and widgets in Chat replies keeping a black background with light skins.
- Made card backgrounds, body text, secondary text, and borders follow the selected skin while preserving separate link and code-highlight colors.

Install over an existing version to keep the skin library. Reapply the skin after upgrading.

## 1.0.1 · 2026-11-05

- **New interface**: Use a charcoal background and yellow-green accents across the skin library, creator, market, instance manager, and update window.
- **Layout updates**: Give skin images and previews more space, reorganize global tools and connection actions, and make color options scrollable in smaller windows.
- **Interaction feedback**: Refine hover, selection, focus, and window-transition animations while following the system's reduced-motion setting.
- **Updated fonts**: Include open-source Inter and Space Grotesk fonts with SIL Open Font License 1.1 notices.

Install over an existing version to keep the skin library. The installer does not include skins; download them from the market or import them yourself.

## 1.0.0

First release with skin management, creation, preview, and application features.

- **Skin library**: Search, import folders and ZIP files, export, and delete skins.
- **Visual creator**: Edit background images, colors, opacity, and component styles with light and dark variants, page scenarios, undo, and redo.
- **Preview**: View home and conversation scenarios, switch appearance and sidebar, and compare with the native interface. The preview adapts to the window size.
- **Skin market**: Search and filter skins, view author and copyright details, preview large images, and download skins to the library.
- **Apply skins**: Apply or update a skin through a local debugging connection, or restore the native appearance.
- **Instance management**: View running Codex instances, choose a connection target, and exit a selected instance.
- **Updates**: Automatically check for and download new releases; the user starts installation.

Supports Windows x64, the Microsoft Store version of the Codex desktop app, and the WebView2 Runtime. The installer does not include skins; download them from the market or import them yourself.
