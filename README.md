# Jellyfin File Manager

![File Manager for Jellyfin](docs/assets/banner.png)

| Grid view with thumbnails | Selection and group actions |
|---|---|
| ![Grid view](docs/assets/screenshot-grid.jpg) | ![Selection](docs/assets/screenshot-selection.jpg) |

A Jellyfin plugin that adds a file browser for administrators to the Dashboard.

[![CI](https://github.com/n36l3c7/jellyfin-plugin-file-manager/actions/workflows/ci.yml/badge.svg)](https://github.com/n36l3c7/jellyfin-plugin-file-manager/actions/workflows/ci.yml)
![Version 1.1.0](https://img.shields.io/badge/version-1.1.0-blue)
![License GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-blue)

Documentation site: <https://n36l3c7.github.io/jellyfin-plugin-file-manager/>

## What it does

File Manager adds a **File Manager** page to the administrator Dashboard side menu. An administrator configures one or more root folders on the server, and the page lets you:

- browse those folders with breadcrumbs,
- sort entries by name, size or modification date (folders always come first), in both views,
- see the details and permissions of a file or folder in a side panel,
- see the number of items and the free space of the volume,
- see hidden files,
- switch between a list and a grid view, with thumbnails for images, and for videos when an image such as `<name>-thumb.jpg`, `<name>-poster.jpg` or `poster.jpg` is in the same folder (the server scales the thumbnails),
- tell file types apart by their icons and colours,
- choose between three tile sizes in the grid view,
- see hints and the next actions in empty folders, searches and trash, and placeholders while loading,
- open the actions of a file or folder with a right-click or long-press,
- select several items and move, copy, delete or download them together,
- drag and drop to move or copy items and to upload files, also onto a folder,
- use keyboard shortcuts to select, rename, delete and move between items,
- download files,
- preview images, videos and audio in a dialog,
- edit small UTF-8 text files and save them with Ctrl/Cmd+S,
- create folders, rename, move and copy files and folders, including between roots,
- upload files and whole folders from the browser, with progress, cancel and an optional size limit,
- follow and cancel long copy, move and extract operations,
- use the pages in English or Italian, with a [translation system open to more languages](https://n36l3c7.github.io/jellyfin-plugin-file-manager/translating.html),
- search for items by name below the current folder,
- download a folder or a selection as one zip archive, and extract `.zip` files into a new folder,
- scan libraries manually, or automatically after changes,
- delete items to a per-root trash, then restore them, delete them permanently or empty the trash.

Names that already exist are never overwritten. When a name is taken, the operation fails with a conflict, and you can choose **Keep both** to pick a free name such as `name (1).ext`.

It is intended for Jellyfin server administrators who want to manage files stored in their media library folders without shell access.

Only administrators can use the file manager.

## Requirements

- Jellyfin Server 12.4 or newer in the 12.x line (target ABI 12.4.0.0)
- To build from source: .NET SDK 10

## Installation

### From the plugin repository (recommended)

1. In Jellyfin open **Dashboard → Plugins → Repositories** (in some versions: **Dashboard → Plugins → Manage Repositories**) and add a repository:
   - Name: `File Manager`
   - URL: `https://github.com/n36l3c7/jellyfin-plugin-file-manager/releases/latest/download/manifest.json`
2. Open the **Catalog**, find **File Manager** under **Administration**, choose the version and install it.
3. Restart Jellyfin.
4. Open **Dashboard → Plugins → File Manager** and add one or more root folders.
5. Open **Dashboard → File Manager**.

**Updates:** new versions appear in the catalog and on the **My Plugins** page. Install them from there, then restart Jellyfin.

Versions before 0.5.0 are not in the repository and can only be built from source.

### Manual installation

Use this method if you do not want to use the plugin repository. Download `file-manager_<version>.zip` from the [GitHub releases page](https://github.com/n36l3c7/jellyfin-plugin-file-manager/releases), then:

1. Extract `Jellyfin.Plugin.FileManager.dll` from the zip and copy it into the plugin folder of your Jellyfin configuration directory. For version 1.1.0 the folder is:

   ```text
   <jellyfin config dir>/plugins/FileManager_1.1.0.0/
   ```

   With Docker, the plugin folder is `/config/plugins/FileManager_1.1.0.0/` inside the container.

2. Restart Jellyfin.
3. Open **Dashboard → Plugins → File Manager** and add one or more root folders.
4. Open **Dashboard → File Manager**.

Building from source is described in the [Development](#development) section.

### Upgrading

Plugin repository installations are updated from the catalog, as described above. For a manual installation from an earlier version, copy the 1.1.0 DLL into `plugins/FileManager_1.1.0.0/` and restart Jellyfin. Root folders are kept in the plugin configuration file. The new settings take their default values.

## Quickstart

The commands below build the plugin and install it into a Jellyfin instance running in Docker. Replace the container name `jellyfin` with yours.

```sh
git clone https://github.com/n36l3c7/jellyfin-plugin-file-manager.git
cd jellyfin-plugin-file-manager
dotnet publish src/Jellyfin.Plugin.FileManager -c Release -o publish
docker exec jellyfin mkdir -p /config/plugins/FileManager_1.1.0.0
docker cp publish/Jellyfin.Plugin.FileManager.dll jellyfin:/config/plugins/FileManager_1.1.0.0/
docker restart jellyfin
```

Then, in Jellyfin, go to **Dashboard → Plugins → File Manager**, add a root folder, and open **Dashboard → File Manager**.

The folder you add must exist inside the container. If your media is on the host, mount it into the container first, for example `-v /srv/media:/media`, and then configure `/media` as the root path. A read-only mount (`:ro`) allows browsing and downloads only; create, rename, move, copy, upload and delete need a read-write mount.

## Configuration

Roots are managed in **Dashboard → Plugins → File Manager**. Each root has:

| Field  | Description                                                                                   |
|--------|-----------------------------------------------------------------------------------------------|
| `Id`   | Stable identifier used by clients to address the root. Created by the settings page.        |
| `Name` | Display name shown in the user interface.                                                     |
| `Path` | Absolute path of the folder on the server. Under Docker, this is the path inside the container. |

The plugin also has two general settings:

| Setting                       | Default | Description                                                                 |
|-------------------------------|---------|-----------------------------------------------------------------------------|
| Trash retention (days)        | `30`    | How long trash items are kept before the daily purge task removes them. `0` keeps items until you delete them manually. |
| Maximum upload size (MiB)     | `0`     | Largest file accepted by an upload. `0` means no limit.                     |
| Scan libraries after changes  | `true`  | Starts a library scan one minute after the last change made with the file manager. Turn it off to scan manually. |
| Maximum extracted size (MiB)  | `51200` | Largest total size a zip archive may extract to. `0` means no limit.        |

Each root has its own trash in a `.trash` folder inside the root. Deleting is instant and needs no extra space. An item on a different file system than its root, such as a mount point inside the root, cannot be moved to the trash and must be deleted permanently.

Settings are stored in `<jellyfin config dir>/plugins/configurations/Jellyfin.Plugin.FileManager.xml`. Example content:

```xml
<?xml version="1.0" encoding="utf-8"?>
<PluginConfiguration xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
  <Roots>
    <RootFolder>
      <Id>3f2c9a1e7b4d4c0a8e5f6a7b8c9d0e1f</Id>
      <Name>Media</Name>
      <Path>/media</Path>
    </RootFolder>
  </Roots>
  <TrashRetentionDays>30</TrashRetentionDays>
  <MaxUploadSizeMiB>0</MaxUploadSizeMiB>
  <ScanLibraryAfterChanges>true</ScanLibraryAfterChanges>
  <MaxExtractSizeMiB>51200</MaxExtractSizeMiB>
</PluginConfiguration>
```

The `Id` value shown above is an example; the settings page generates the real one.

## Security model

- Nothing outside the configured roots is reachable.
- The browser sends a root `Id` and a path relative to that root, never an absolute path.
- Path segments `.` and `..` are rejected.
- Symbolic links are followed only when their real target stays inside the same root. Rename, move and delete act on a link itself, never on its target. Recursive copy and delete never follow links; links inside a copied folder are skipped and reported.
- Downloads and every read or write verify the real location of the opened file, so a folder replaced by a symbolic link during a request cannot redirect it outside the root.
- New names are validated: separators, control characters, trailing dots or spaces, and Windows device names are rejected.
- The `.trash` folder of a root is hidden from listings and cannot be addressed directly.
- Downloads use a random, single-file ticket valid for two minutes, so the session token never appears in a URL. The number of live tickets is capped.
- Preview tickets (`Inline: true`) are valid for six hours and work without a login for anyone who has the link. The link is only handed to the administrator's browser.
- Inline responses are limited to a fixed list of image, video and audio types and are sent with `X-Content-Type-Options: nosniff` and a sandboxing Content-Security-Policy. SVG, HTML and other scriptable types are never served inline.
- Saving a text file replaces it with a new file: the owner, group and permission bits are restored when the server is allowed to; otherwise the new file belongs to the Jellyfin user and gets permissions that are never broader than before, which can remove group access. ACLs and hard links are not preserved. Editing through a symbolic link changes the real file, not the link.
- Search never follows symbolic links.
- Zip downloads leave out symbolic links, special files and unreadable items.
- Archive extraction refuses the whole archive if any entry has an unsafe path (parent segments, absolute paths, drive letters, reserved or invalid names) or a duplicate name. Symbolic-link and special entries are skipped, each entry is checked against its recorded size and checksum, and limits apply to the number of entries (100 000), the folder depth (256) and the total extracted size. Extraction happens in a temporary folder that is renamed only when complete.
- Access is limited to administrators.

Known limitations: hard links and bind mounts inside a root cannot be told apart from ordinary files, and a symbolic link that cannot be read is refused rather than followed. Rename, move and delete rely on checks made immediately before the operation, so roots should not be writable by untrusted programs. Only regular files can be read: named pipes, sockets and similar special files are refused, and a folder that contains one cannot be copied. A folder that contains symbolic links cannot be moved to another file system, only copied. Folder trees deeper than 256 levels cannot be copied or deleted recursively. On macOS the location of opened files is not verified. Only `.zip` archives can be extracted, and encrypted archives are refused. Purging a very large trash item delays other trash operations until it finishes. The thumbnail of a permanently deleted image stays in the server cache until it is evicted.

## Network file systems

The plugin is tested on SMB 3.0, NFSv3 and NFSv4.2 mounts. Some guarantees depend on what the file system offers:

- On NFS, and on file systems without hard links, a rename or move cannot be made exclusive for folders: a name created by another program at the same instant can be replaced, and an empty folder with the target name is replaced.
- On SMB, a folder that holds files in use by another program cannot be renamed, moved or deleted until they are closed.
- Permissions and owners are those of the mount. Symbolic links need a mount option such as `mfsymlinks`, and names with backslashes are refused on SMB.
- A mount that stops answering holds the requests that use it, thumbnails included, until it recovers.

The name `.trash` is reserved in every folder of a root: such folders are hidden, cannot be opened or created, and are left out of copies and archives. A folder that contains one cannot be moved to another volume.

## Copies, uploads and partial files

Copies and uploads are written under a temporary name, `.<name>.<random>.part`, and renamed when complete. If the server stops during a transfer, such files and folders can be left behind. Leftover `.part` files and folders can be deleted only when no operation is running. They can also remain when the destination folder is renamed or moved to the trash during an operation.

Large copies and moves across file systems, zip downloads and archive extractions run inside the request and can take a long time. Keep the page open until the operation finishes. The page shows the progress of long copies, moves and extractions, and can cancel them.

## HTTP API

The plugin exposes a JSON API under `/FileManager`. Property names use PascalCase. Requests require an administrator session, except the download endpoints, which use the ticket as their credential. Errors use RFC 7807 problem JSON, whose `title` is the error code.

| Method | Path                                          | Purpose                               |
|--------|-----------------------------------------------|---------------------------------------|
| GET    | `/FileManager/Roots`                          | List configured roots                 |
| GET    | `/FileManager/Items?rootId=&path=`            | List the entries of a folder          |
| GET    | `/FileManager/Space?rootId=&path=`            | Free and total space of a folder's volume |
| GET    | `/FileManager/Thumbnails?rootId=&path=&size=` | Scaled image of a file (size 160, 320 or 640) |
| POST   | `/FileManager/Folders`                        | Create a folder                       |
| POST   | `/FileManager/Items/Rename`                   | Rename a file or folder               |
| POST   | `/FileManager/Items/Move`                     | Move a file or folder                 |
| POST   | `/FileManager/Items/Copy`                     | Copy a file or folder                 |
| DELETE | `/FileManager/Items?rootId=&path=&permanent=` | Delete to trash, or permanently       |
| POST   | `/FileManager/Uploads?rootId=&path=&name=`    | Upload a file                         |
| GET    | `/FileManager/Trash?rootId=`                  | List trash items                      |
| POST   | `/FileManager/Trash/{id}/Restore?rootId=`     | Restore a trash item                  |
| DELETE | `/FileManager/Trash/{id}?rootId=`             | Delete one trash item permanently     |
| DELETE | `/FileManager/Trash?rootId=`                  | Empty the trash of a root             |
| POST   | `/FileManager/DownloadTickets`                | Create a single-file download ticket  |
| GET    | `/FileManager/Downloads/{ticket}`             | Download a file (supports `Range`)    |
| GET    | `/FileManager/Text?rootId=&path=`             | Read a text file for the editor       |
| PUT    | `/FileManager/Text`                           | Save a text file                      |
| GET    | `/FileManager/Search?rootId=&path=&query=&limit=` | Search items by name below a folder |
| POST   | `/FileManager/ArchiveTickets`                 | Create a ticket to download a folder, a file or a selection as zip |
| GET    | `/FileManager/Archives/{ticket}`              | Download that zip (the ticket is the credential) |
| POST   | `/FileManager/Archives/Extract`               | Extract a `.zip` file into a new folder |
| POST   | `/FileManager/LibraryScan`                    | Scan all libraries                    |
| GET    | `/FileManager/Operations/{id}`                | Progress of a long copy, move or extraction |
| DELETE | `/FileManager/Operations/{id}`                | Cancel a long operation               |

The full reference, including request bodies and the error table, is on the [documentation site](https://n36l3c7.github.io/jellyfin-plugin-file-manager/api.html).

## Stability

The project follows [Semantic Versioning](https://semver.org/spec/v2.0.0.html). From 1.0.0, the HTTP API under `/FileManager` and the plugin settings are stable: a breaking change needs a new major version.

## Development

Prerequisites: .NET SDK 10.

```sh
dotnet build
dotnet test
dotnet format --verify-no-changes
```

To apply formatting fixes, run `dotnet format` without `--verify-no-changes`.

### Build from source

```sh
dotnet publish src/Jellyfin.Plugin.FileManager -c Release -o publish
```

The plugin DLL is written to `publish/Jellyfin.Plugin.FileManager.dll`.

### Releasing

1. Bump `Version` in `Directory.Build.props`.
2. Update `CHANGELOG.md`.
3. Merge the change into `main`.
4. Push a `vX.Y.Z` tag. The release workflow builds `file-manager_<version>.zip`, updates the repository manifest and publishes the GitHub release.

## Contributing

1. Create a branch from `main`, for example `feat/short-description` or `fix/short-description`.
2. Make your change, and make sure `dotnet build`, `dotnet test` and `dotnet format --verify-no-changes` pass.
3. Write commit messages in the [Conventional Commits](https://www.conventionalcommits.org/) format, for example `feat: add folder sorting` or `docs: clarify Docker setup`.
4. Open a pull request against `main` and describe the scope and how to test it.

### Translations

Texts live in `src/Jellyfin.Plugin.FileManager/Web/strings/`, with `en.json` as the reference; missing keys fall back to English. To add a language, copy `en.json` to `<tag>.json`, translate the values, add the tag to `LANGUAGES` in `Web/i18n.js`, register the page `filemanagerstrings-<tag>` in `Plugin.cs`, and run `python3 build/check_strings.py`. See [Translating](https://n36l3c7.github.io/jellyfin-plugin-file-manager/translating.html).

## License

This project is licensed under the GNU General Public License v3.0. See [LICENSE](LICENSE).
