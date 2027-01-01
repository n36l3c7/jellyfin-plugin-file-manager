const STORAGE_KEY = 'fileManager.location';
const SIZE_UNITS = ['B', 'KiB', 'MiB', 'GiB', 'TiB', 'PiB'];
const SETTINGS_PAGE = 'configurationpage?name=filemanagerconfig';

const collator = new Intl.Collator(undefined, { numeric: true });

const COMPARERS = {
    name: (a, b) => collator.compare(a.Name, b.Name),
    size: (a, b) => (a.Size ?? 0) - (b.Size ?? 0),
    modified: (a, b) => Date.parse(a.Modified) - Date.parse(b.Modified)
};

function sortEntries(entries, sort) {
    const direction = sort.ascending ? 1 : -1;
    return [...entries].sort((a, b) =>
        Number(b.IsDirectory) - Number(a.IsDirectory)
        || direction * (COMPARERS[sort.key](a, b) || COMPARERS.name(a, b)));
}

function formatSize(bytes) {
    if (bytes === null || bytes === undefined) {
        return '';
    }

    let value = bytes;
    let unit = 0;
    while (value >= 1024 && unit < SIZE_UNITS.length - 1) {
        value /= 1024;
        unit++;
    }

    const digits = unit === 0 ? 0 : 1;
    return `${value.toLocaleString(undefined, { maximumFractionDigits: digits })} ${SIZE_UNITS[unit]}`;
}

function parentPath(path) {
    return path.split('/').slice(0, -1).join('/');
}

function readSavedLocation() {
    try {
        return JSON.parse(sessionStorage.getItem(STORAGE_KEY));
    } catch {
        // Storage is unavailable or the value is corrupt: start from the first root.
        return null;
    }
}

function saveLocation(location) {
    try {
        sessionStorage.setItem(STORAGE_KEY, JSON.stringify(location));
    } catch {
        // Remembering the location is optional, browsing works without storage.
    }
}

function getJson(route, query) {
    return ApiClient.fetch({ url: ApiClient.getUrl(route, query), type: 'GET', dataType: 'json' });
}

function fetchListing(rootId, path) {
    return getJson('FileManager/Items', path ? { rootId, path } : { rootId });
}

async function errorMessage(error) {
    if (error && typeof error.json === 'function') {
        try {
            const problem = await error.json();
            if (problem.detail || problem.title) {
                return problem.detail || problem.title;
            }
        } catch {
            // The body is not problem JSON: fall back to the status code.
        }

        return `The server returned status ${error.status}.`;
    }

    return (error && error.message) || 'Unable to reach the server.';
}

function createIcon(name, extraClass) {
    const icon = document.createElement('span');
    icon.className = `material-icons ${name}`;
    if (extraClass) {
        icon.classList.add(extraClass);
    }

    icon.setAttribute('aria-hidden', 'true');
    return icon;
}

function createHiddenText(text) {
    const span = document.createElement('span');
    span.className = 'fmHidden';
    span.textContent = text;
    return span;
}

function createPlainButton(text, onClick) {
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'fmPlainButton';
    button.textContent = text;
    button.addEventListener('click', onClick);
    return button;
}

function createCell(content, className) {
    const cell = document.createElement('td');
    if (className) {
        cell.className = className;
    }

    cell.append(content);
    return cell;
}

export default function (view) {
    const rootSelect = view.querySelector('.fmRootSelect');
    const upButton = view.querySelector('.fmUp');
    const refreshButton = view.querySelector('.fmRefresh');
    const breadcrumb = view.querySelector('.fmBreadcrumb');
    const errorBox = view.querySelector('.fmError');
    const status = view.querySelector('.fmStatus');
    const noRoots = view.querySelector('.fmNoRoots');
    const noRootsMessage = view.querySelector('.fmNoRootsMessage');
    const table = view.querySelector('.fmTable');
    const body = table.querySelector('tbody');
    const sortHeaders = Array.from(table.querySelectorAll('th[data-sort]'));

    const sort = { key: 'name', ascending: true };
    let roots = [];
    let listing = null;
    // Only the latest request may update the page.
    let requestId = 0;

    function showError(message) {
        errorBox.textContent = message;
        errorBox.hidden = !message;
    }

    function setLoading(loading) {
        table.setAttribute('aria-busy', String(loading));
        if (loading) {
            status.textContent = 'Loading...';
        } else {
            const isEmpty = listing !== null && listing.Entries.length === 0;
            status.textContent = isEmpty ? 'This folder is empty' : '';
        }
    }

    function beginRequest() {
        showError('');
        setLoading(true);
        return ++requestId;
    }

    async function fail(error, id) {
        const message = await errorMessage(error);
        if (id !== requestId) {
            return;
        }

        setLoading(false);
        showError(message);
        rootSelect.value = listing ? listing.RootId : '';
    }

    async function download(entry, button) {
        const rootId = listing.RootId;
        showError('');
        button.disabled = true;
        try {
            const { Ticket } = await ApiClient.ajax({
                type: 'POST',
                url: ApiClient.getUrl('FileManager/DownloadTickets'),
                data: JSON.stringify({ RootId: rootId, Path: entry.Path }),
                contentType: 'application/json',
                dataType: 'json'
            });
            const link = document.createElement('a');
            link.href = ApiClient.getUrl(`FileManager/Downloads/${encodeURIComponent(Ticket)}`);
            link.download = entry.Name;
            view.append(link);
            link.click();
            link.remove();
        } catch (error) {
            showError(await errorMessage(error));
        } finally {
            button.disabled = false;
        }
    }

    function createDownloadButton(entry) {
        // The custom elements polyfill in jellyfin-web rejects the options
        // argument of createElement and upgrades through the attribute instead.
        const button = document.createElement('button');
        button.setAttribute('is', 'paper-icon-button-light');
        button.type = 'button';
        button.className = 'paper-icon-button-light';
        button.title = 'Download';
        button.setAttribute('aria-label', `Download ${entry.Name}`);
        button.append(createIcon('file_download'));
        button.addEventListener('click', () => download(entry, button));
        return button;
    }

    function createNameContent(entry) {
        const container = document.createElement('div');
        container.className = 'fmNameCell';
        container.append(createIcon(entry.IsDirectory ? 'folder' : 'insert_drive_file'));

        let name;
        if (entry.IsDirectory) {
            name = createPlainButton(entry.Name, () => openFolder(listing.RootId, entry.Path));
        } else {
            name = document.createElement('span');
            name.textContent = entry.Name;
        }

        name.classList.add('fmName');
        container.append(name);

        if (entry.IsLink) {
            const linkIcon = createIcon('link', 'fmLinkIcon');
            linkIcon.title = 'Symbolic link';
            container.append(linkIcon, createHiddenText('(symbolic link)'));
        }

        return container;
    }

    function createRow(entry) {
        const row = document.createElement('tr');
        const modified = new Date(entry.Modified).toLocaleString();
        row.append(
            createCell(createNameContent(entry)),
            createCell(entry.IsDirectory ? '' : formatSize(entry.Size)),
            createCell(modified, 'fmModified'),
            createCell(entry.IsDirectory ? '' : createDownloadButton(entry)));
        return row;
    }

    function renderRows() {
        body.replaceChildren(...sortEntries(listing.Entries, sort).map(createRow));
        table.hidden = listing.Entries.length === 0;
    }

    function renderSortState() {
        sortHeaders.forEach((header) => {
            if (header.dataset.sort === sort.key) {
                header.setAttribute('aria-sort', sort.ascending ? 'ascending' : 'descending');
            } else {
                header.removeAttribute('aria-sort');
            }
        });
    }

    function renderBreadcrumb() {
        const root = roots.find((candidate) => candidate.Id === listing.RootId);
        const segments = listing.Path ? listing.Path.split('/') : [];
        const names = [root ? root.Name : 'Folder', ...segments];
        const nodes = names.flatMap((name, index) => {
            const path = segments.slice(0, index).join('/');
            const crumb = createPlainButton(name, () => openFolder(listing.RootId, path));
            if (index === names.length - 1) {
                crumb.setAttribute('aria-current', 'location');
            }

            if (index === 0) {
                return [crumb];
            }

            const separator = document.createElement('span');
            separator.className = 'fmCrumbSeparator';
            separator.setAttribute('aria-hidden', 'true');
            separator.textContent = '/';
            return [separator, crumb];
        });
        breadcrumb.replaceChildren(...nodes);
    }

    // Rendering replaces or disables controls; keyboard users must not lose their place.
    function restoreFocus(previous) {
        if (!previous || (previous.isConnected && !previous.disabled && previous.offsetParent !== null)) {
            return;
        }

        const target = body.querySelector('button') || breadcrumb.querySelector('[aria-current]');
        target?.focus();
    }

    function showListing(result) {
        const focused = view.contains(document.activeElement) ? document.activeElement : null;
        listing = result;
        rootSelect.value = result.RootId;
        upButton.disabled = !result.Path;
        renderBreadcrumb();
        renderRows();
        setLoading(false);
        restoreFocus(focused);
        saveLocation({ rootId: result.RootId, path: result.Path });
    }

    async function openFolder(rootId, path) {
        const id = beginRequest();
        try {
            const result = await fetchListing(rootId, path);
            if (id === requestId) {
                showListing(result);
            }
        } catch (error) {
            await fail(error, id);
        }
    }

    function renderRootOptions() {
        rootSelect.replaceChildren(...roots.map((root) => {
            const option = document.createElement('option');
            option.value = root.Id;
            option.textContent = root.Available ? root.Name : `${root.Name} (unavailable)`;
            option.disabled = !root.Available;
            return option;
        }));
    }

    function clearListing() {
        listing = null;
        upButton.disabled = true;
        breadcrumb.replaceChildren();
        body.replaceChildren();
        table.hidden = true;
    }

    function showNoRoots() {
        clearListing();
        setLoading(false);
        noRootsMessage.textContent = roots.length === 0
            ? 'No folders are configured yet.'
            : 'None of the configured folders is currently available.';
        noRoots.hidden = false;
    }

    async function fetchInitialListing() {
        const available = roots.filter((root) => root.Available);
        const saved = readSavedLocation();
        if (saved && available.some((root) => root.Id === saved.rootId)) {
            try {
                return await fetchListing(saved.rootId, saved.path);
            } catch {
                // The remembered folder is gone or no longer allowed: fall back to the first root.
            }
        }

        return fetchListing(available[0].Id, '');
    }

    // Reloads the roots and returns to the last visited folder.
    async function reload() {
        const id = beginRequest();
        noRoots.hidden = true;
        try {
            const result = await getJson('FileManager/Roots');
            if (id !== requestId) {
                return;
            }

            roots = result;
            renderRootOptions();
            if (!roots.some((root) => root.Available)) {
                showNoRoots();
                return;
            }

            if (listing && !roots.some((root) => root.Id === listing.RootId && root.Available)) {
                clearListing();
            }

            const initial = await fetchInitialListing();
            if (id === requestId) {
                showListing(initial);
            }
        } catch (error) {
            await fail(error, id);
        }
    }

    rootSelect.addEventListener('change', () => openFolder(rootSelect.value, ''));
    upButton.addEventListener('click', () => openFolder(listing.RootId, parentPath(listing.Path)));
    refreshButton.addEventListener('click', reload);
    view.querySelector('.fmSettings').addEventListener('click', () => Dashboard.navigate(SETTINGS_PAGE));

    sortHeaders.forEach((header) => {
        header.querySelector('button').addEventListener('click', () => {
            const key = header.dataset.sort;
            sort.ascending = sort.key === key ? !sort.ascending : true;
            sort.key = key;
            renderSortState();
            if (listing) {
                renderRows();
            }
        });
    });

    view.addEventListener('viewshow', reload);
}
