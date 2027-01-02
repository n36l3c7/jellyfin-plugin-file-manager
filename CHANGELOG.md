# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.1.0] - 2027-01-02

### Added

- Download of several selected items as one zip (`Paths` in `POST /FileManager/ArchiveTickets`).

## [1.0.0] - 2027-01-02

### Added

- A warning in the settings about roots that contain the server's own folders or overlap.
- Icons by file type, with a colour for each kind.
- Empty folders, empty searches and the empty trash show a hint and the next actions.
- Loading placeholders, and short transitions that respect the reduced motion setting.
- Three tile sizes in grid view.
- An icon for the plugin in the Jellyfin catalog.

### Changed

- The HTTP API and the configuration format are now stable: breaking changes need a new major version.

### Fixed

- A move of a folder to another volume could delete the originals although the copy was incomplete, when the destination or its temporary `.part` folder was deleted or renamed during the move. Originals are now removed only when their copy exists, and a staged result is checked before it is published.
- Saving text files and extracting archives failed on SMB shares; moving and renaming failed on NFS. The plugin is now tested on SMB 3.0, NFSv3 and NFSv4.2 mounts.
- A file with a modification time outside the supported range made its folder unusable. Such times are shown as 1970-01-01.
- A failed read of a folder, such as a stale network handle, is reported as an error message instead of a server error.

### Security

- The name `.trash` is reserved at any depth, so a root inside another root no longer exposes its trash.
- Device files and other special files are refused instead of being read as regular files.
- Drags started in another tab are ignored.
- The release workflow builds with a read-only token and publishes in a separate job.

## [0.9.0] - 2027-01-02

### Added

- An Italian translation of the pages, and a translation system open to more languages.
- Upload of whole folders, with a button and by drag and drop.
- Thumbnails scaled by the server (`GET /FileManager/Thumbnails`).
- Progress and cancel for long copy, move and extract operations (`operationId`, `GET` and `DELETE /FileManager/Operations/{id}`).

### Changed

- The grid and the details panel no longer load original images for thumbnails.
- The page uses the full width of the window.

## [0.8.0] - 2027-01-02

### Added

- Multi-selection in the folder view and in search results, with group move, copy and delete.
- Drag and drop to move entries (copy with Ctrl, or Option on macOS) and to upload files, also onto a folder.
- Keyboard shortcuts for selecting, renaming, deleting and moving between entries.

## [0.7.0] - 2027-01-02

### Added

- A details panel for the current file or folder, with its main actions.
- Sorting by name, size or modification date from the toolbar, which also works in the grid view.
- A status bar with the number of items and the free space of the volume.
- `Mode` (Unix permission bits) in entries, and `GET /FileManager/Space`, in the API.

### Changed

- Redesigned toolbar with icon buttons, and a combined location and search bar.

## [0.6.0] - 2027-01-02

### Added

- Right-click (or long-press) on a file or folder opens its action menu.
- Grid view, switched from the toolbar and remembered by the browser.
- The grid shows thumbnails for images, and for videos when an image such as `<name>-thumb.jpg`, `<name>-poster.jpg` or `poster.jpg` is in the same folder. Thumbnails load the original image files: the server does not resize them.

### Fixed

- The action menu is no longer cut off at the bottom of the screen: it opens upwards when needed and scrolls when it is taller than the window.

## [0.5.0] - 2027-01-02

### Added

- The plugin can be installed and updated from the Jellyfin plugin catalog through a plugin repository. Repository URL: `https://github.com/n36l3c7/jellyfin-plugin-file-manager/releases/latest/download/manifest.json`
- Every release on GitHub now carries the plugin as `file-manager_<version>.zip` and the repository manifest; both are produced automatically when a version tag is pushed.

### Changed

- Installation instructions now recommend the plugin repository; manual installation from the release zip remains documented.

## [0.4.0] - 2027-01-02

### Added

- Recursive search by name below the current folder (case-insensitive), with a results view that shows each item's location; "Open location" jumps to the containing folder. At most 200 results are shown; a notice asks to refine the search when there are more. Symbolic links are never followed by the search.
- "Download as zip" for folders: the archive is built on the fly and streamed without using disk space or compression (media files are already compressed). Symbolic links, special files and unreadable items are left out.
- "Extract" for `.zip` files: the content is extracted into a new folder named after the archive, in a destination of your choice. Name conflicts follow the usual rule (Keep both).
- "Scan libraries" button, and an automatic library scan one minute after the last change made with the file manager.
- Settings: "Scan libraries after changes" (`ScanLibraryAfterChanges`, default on) and "Maximum extracted size (MiB)" (`MaxExtractSizeMiB`, default 51200, 0 = no limit).
- API (administrator-only unless noted): `GET /FileManager/Search?rootId=&path=&query=&limit=` returns `{RootId, Path, Query, Entries, Truncated}` (limit default 200, max 1000; stops after 15 seconds with `Truncated: true`).
- API: `POST /FileManager/ArchiveTickets` with body `{RootId, Path}` returns `{Ticket, Expires}`. `GET /FileManager/Archives/{ticket}` is authorized by the ticket, like downloads, and returns the zip.
- API: `POST /FileManager/Archives/Extract` with body `{RootId, Path, DestinationRootId, DestinationPath, KeepBoth}` returns `{Entry, SkippedLinks}`.
- API: `POST /FileManager/LibraryScan` returns 204.

### Security

- Archive extraction refuses the whole archive if any entry has an unsafe path (parent segments, absolute paths, drive letters, reserved or invalid names) or a duplicate name; symbolic-link and special entries are skipped; entries are checked against their recorded size and checksum; limits apply to the number of entries (100 000), the folder depth (256) and the total extracted size (setting above). Extraction happens in a temporary folder that is renamed only when complete.

## [0.3.0] - 2027-01-02

### Added

- Preview of images (jpg, jpeg, png, gif, webp, bmp, avif), video (mp4, m4v, webm, mkv, mov) and audio (mp3, flac, ogg, oga, opus, m4a, wav, aac) in a dialog: click the file name or choose Preview in the row menu. Images have Previous/Next (also Left/Right arrow keys). Whether a video or audio file plays depends on the codecs the browser supports; otherwise the dialog offers to download it.
- Text editor for small UTF-8 text files (nfo, srt, ass, ssa, vtt, sub, txt, md, log, json, xml, csv, ini, conf, cfg, yml, yaml, m3u, m3u8, cue, lrc): click the name or choose Edit. Limit 1 MiB. Ctrl/Cmd+S saves. Files that use CRLF line endings are saved with CRLF, and a byte order mark is kept. If the file changed on the server after it was opened, the save is refused and the editor offers to reload.
- API: `POST /FileManager/DownloadTickets` accepts `Inline: true` to get a ticket that serves the file inline with its media type (only for the previewable types above; valid 6 hours instead of 2 minutes).
- API: `GET /FileManager/Text?rootId=&path=` returns `{Path, Content, Modified, Size}`.
- API: `PUT /FileManager/Text` with body `{RootId, Path, Content, ExpectedModified}` returns a `FileEntry`. `ExpectedModified` must be the `Modified` value exactly as received.
- Error codes `Unsupported` (415: the type cannot be previewed, or the file is not UTF-8 text) and `Modified` (409: the file changed after it was opened).
- `TooLarge` (413) also applies to text files over 1 MiB.

### Security

- Inline responses are limited to a fixed list of image, video and audio types and are sent with `X-Content-Type-Options: nosniff` and a sandboxing Content-Security-Policy. SVG, HTML and other scriptable types are never served inline.

## [0.2.0] - 2027-01-02

### Added

- Create folders, rename, move and copy files and folders, including between root folders, from a per-row actions menu.
- Upload files from the browser with a button or drag and drop. Uploads are streamed to disk, show progress and can be cancelled. An optional size limit applies.
- Delete to a per-root trash, kept in a `.trash` folder inside each root, with a trash view to restore items, delete them permanently or empty the trash. The delete dialog offers a "Delete permanently" option.
- Scheduled task "Purge file manager trash", run daily, that removes trash items older than the retention period.
- Name conflicts are never resolved by overwriting. An operation that would overwrite fails with a conflict, and the interface offers "Keep both", which picks a free name such as `name (1).ext`.
- Settings "Trash retention (days)" (`TrashRetentionDays`, default 30; 0 keeps items until they are removed manually) and "Maximum upload size (MiB)" (`MaxUploadSizeMiB`, default 0 for no limit).
- HTTP API endpoints under `/FileManager` for folder creation, rename, move, copy, upload, and trash listing, restore and deletion. All are administrator-only.
- Error codes `AlreadyExists`, `TooLarge`, `InvalidName`, `TrashUnavailable` and `IoError`.

### Changed

- Downloads and every read or write verify the real location of the opened file, so a folder replaced by a symbolic link during a request cannot redirect it outside the root.
- A symbolic link whose target is outside the root is listed as a plain entry without size.
- The `.trash` folder of a root is hidden from listings and cannot be addressed directly.

### Security

- Rename, move and delete act on a symbolic link itself, never on its target. Recursive copy and delete never follow links; links inside a copied folder are skipped and reported.
- New names are validated: separators, control characters, trailing dots or spaces, and Windows device names are rejected.
- The number of live download tickets is capped.

## [0.1.0] - 2027-01-01

### Added

- "File Manager" page in the administrator Dashboard side menu.
- Configurable root folders, each with a name and an absolute server path, managed in the plugin settings.
- Folder browsing with breadcrumbs, sorting by name, size or modification date, folders first, and hidden files shown.
- File download through single-use tickets valid for two minutes, so the session token never appears in a URL.
- Read-only HTTP API under `/FileManager` for roots, folder listings and download tickets.
- Path guard: nothing outside the configured roots is reachable, and symbolic links are followed only when their target stays inside the same root.
- Administrator-only access.

[Unreleased]: https://github.com/n36l3c7/jellyfin-plugin-file-manager/compare/v1.1.0...HEAD
[1.1.0]: https://github.com/n36l3c7/jellyfin-plugin-file-manager/releases/tag/v1.1.0
[1.0.0]: https://github.com/n36l3c7/jellyfin-plugin-file-manager/releases/tag/v1.0.0
[0.9.0]: https://github.com/n36l3c7/jellyfin-plugin-file-manager/releases/tag/v0.9.0
[0.8.0]: https://github.com/n36l3c7/jellyfin-plugin-file-manager/releases/tag/v0.8.0
[0.7.0]: https://github.com/n36l3c7/jellyfin-plugin-file-manager/releases/tag/v0.7.0
[0.6.0]: https://github.com/n36l3c7/jellyfin-plugin-file-manager/releases/tag/v0.6.0
[0.5.0]: https://github.com/n36l3c7/jellyfin-plugin-file-manager/releases/tag/v0.5.0
[0.4.0]: https://github.com/n36l3c7/jellyfin-plugin-file-manager/releases/tag/v0.4.0
[0.3.0]: https://github.com/n36l3c7/jellyfin-plugin-file-manager/releases/tag/v0.3.0
[0.2.0]: https://github.com/n36l3c7/jellyfin-plugin-file-manager/releases/tag/v0.2.0
[0.1.0]: https://github.com/n36l3c7/jellyfin-plugin-file-manager/releases/tag/v0.1.0
