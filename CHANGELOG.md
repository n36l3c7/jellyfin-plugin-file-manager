# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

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

[Unreleased]: https://github.com/n36l3c7/jellyfin-plugin-file-manager/compare/v0.2.0...HEAD
[0.2.0]: https://github.com/n36l3c7/jellyfin-plugin-file-manager/releases/tag/v0.2.0
[0.1.0]: https://github.com/n36l3c7/jellyfin-plugin-file-manager/releases/tag/v0.1.0
