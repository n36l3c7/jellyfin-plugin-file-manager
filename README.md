# Jellyfin File Manager

A Jellyfin plugin that adds a file browser for administrators to the Dashboard.

[![CI](https://github.com/n36l3c7/jellyfin-plugin-file-manager/actions/workflows/ci.yml/badge.svg)](https://github.com/n36l3c7/jellyfin-plugin-file-manager/actions/workflows/ci.yml)
![Version 0.1.0](https://img.shields.io/badge/version-0.1.0-blue)
![License GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-blue)

Documentation site: <https://n36l3c7.github.io/jellyfin-plugin-file-manager/>

## What it does

File Manager adds a **File Manager** page to the administrator Dashboard side menu. An administrator configures one or more root folders on the server, and the page lets you:

- browse those folders with breadcrumbs,
- sort entries by name, size or modification date (folders always come first),
- see hidden files,
- download files.

Version 0.1.0 is **read-only**. Creating, renaming, moving, copying, uploading, deleting and editing are planned for later releases; see the [roadmap](#roadmap).

It is intended for Jellyfin server administrators who want to inspect or retrieve files stored in their media library folders without shell access.

Only administrators can use the file manager.

## Requirements

- Jellyfin Server 12.4 (target ABI 12.4.0.0)
- To build from source: .NET SDK 10

## Installation

Manual installation for version 0.1.0:

1. Build the plugin:

   ```sh
   dotnet publish src/Jellyfin.Plugin.FileManager -c Release -o publish
   ```

2. Copy `publish/Jellyfin.Plugin.FileManager.dll` into the plugin folder of your Jellyfin configuration directory:

   ```text
   <jellyfin config dir>/plugins/FileManager_0.1.0.0/
   ```

   With Docker, the plugin folder is `/config/plugins/FileManager_0.1.0.0/` inside the container.

3. Restart Jellyfin.
4. Open **Dashboard → Plugins → File Manager** and add one or more root folders.
5. Open **Dashboard → File Manager**.

## Quickstart

The commands below build the plugin and install it into a Jellyfin instance running in Docker. Replace the container name `jellyfin` with yours.

```sh
git clone https://github.com/n36l3c7/jellyfin-plugin-file-manager.git
cd jellyfin-plugin-file-manager
dotnet publish src/Jellyfin.Plugin.FileManager -c Release -o publish
docker exec jellyfin mkdir -p /config/plugins/FileManager_0.1.0.0
docker cp publish/Jellyfin.Plugin.FileManager.dll jellyfin:/config/plugins/FileManager_0.1.0.0/
docker restart jellyfin
```

Then, in Jellyfin, go to **Dashboard → Plugins → File Manager**, add a root folder, and open **Dashboard → File Manager**.

The folder you add must exist inside the container. If your media is on the host, mount it into the container first, for example `-v /srv/media:/media:ro`, and then configure `/media` as the root path. Read-only mounts are sufficient for version 0.1.0.

## Configuration

Roots are managed in **Dashboard → Plugins → File Manager**. Each root has:

| Field  | Description                                                                                   |
|--------|-----------------------------------------------------------------------------------------------|
| `Id`   | Stable identifier used by clients to address the root. Created by the settings page.        |
| `Name` | Display name shown in the user interface.                                                     |
| `Path` | Absolute path of the folder on the server. Under Docker, this is the path inside the container. |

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
</PluginConfiguration>
```

The `Id` value shown above is an example; the settings page generates the real one.

## Security model

- Nothing outside the configured roots is reachable.
- The browser sends a root `Id` and a path relative to that root, never an absolute path.
- Path segments `.` and `..` are rejected.
- Symbolic links are followed only when their real target stays inside the same root.
- Downloads use a random, single-file ticket valid for two minutes, so the session token never appears in a URL.
- Access is limited to administrators.

Known limitations: hard links and bind mounts inside a root cannot be told apart from ordinary files, and a symbolic link that cannot be read is refused rather than followed. The checks assume nothing else replaces folders with links while a request is running.

## HTTP API

The plugin exposes a small JSON API under `/FileManager`. Requests require an administrator session, except the download endpoint, which uses the ticket as its credential. Errors use RFC 7807 problem JSON.

| Method | Path                               | Purpose                          |
|--------|------------------------------------|----------------------------------|
| GET    | `/FileManager/Roots`               | List configured roots            |
| GET    | `/FileManager/Items?rootId=&path=` | List the entries of a folder     |
| POST   | `/FileManager/DownloadTickets`     | Create a single-file download ticket |
| GET    | `/FileManager/Downloads/{ticket}`  | Download a file (supports `Range`) |

The full reference, including the error table, is on the [documentation site](https://n36l3c7.github.io/jellyfin-plugin-file-manager/api.html).

## Roadmap

- **0.2.0**: create folder, rename, move, copy, upload, trash with restore
- **0.3.0**: media preview and text editor
- **0.4.0**: recursive search, zip and unzip, library scan trigger
- **0.5.0**: installable plugin repository manifest and release automation

Planned features are not available in 0.1.0.

## Development

Prerequisites: .NET SDK 10.

```sh
dotnet build
dotnet test
dotnet format --verify-no-changes
```

To apply formatting fixes, run `dotnet format` without `--verify-no-changes`.

## Contributing

1. Create a branch from `main`, for example `feat/short-description` or `fix/short-description`.
2. Make your change, and make sure `dotnet build`, `dotnet test` and `dotnet format --verify-no-changes` pass.
3. Write commit messages in the [Conventional Commits](https://www.conventionalcommits.org/) format, for example `feat: add folder sorting` or `docs: clarify Docker setup`.
4. Open a pull request against `main` and describe the scope and how to test it.

## License

This project is licensed under the GNU General Public License v3.0. See [LICENSE](LICENSE).
