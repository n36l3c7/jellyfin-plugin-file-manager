import { describeServerError, getLocale, loadStrings, localizeDocument, t, tn } from './configurationpage?name=filemanageri18n';

const PLUGIN_ID = 'a7c1d6f2-5b3e-4c8a-9e41-2f6d8b0c73a5';
const STORAGE_KEY = 'fileManager.location';
const VIEW_MODE_KEY = 'fileManager.viewMode';
const DETAILS_KEY = 'fileManager.details';
const TILE_SIZE_KEY = 'fileManager.tileSize';
// Marks a drag of listed entries, as opposed to one of files from outside the page.
const DRAG_TYPE = 'application/x-file-manager-entries';
// How many failed names a group action reports.
const MAX_REPORTED_NAMES = 5;
// Narrower windows start with the details panel closed.
const DETAILS_MIN_WIDTH = 900;
const MENU_MARGIN = 8;
const SIDECAR_EXTENSIONS = ['jpg', 'jpeg', 'png', 'webp'];
const MAX_THUMBNAIL_REQUESTS = 4;
const MAX_CACHED_THUMBNAILS = 300;
const LARGE_THUMBNAIL_SIZE = 640;
const TILE_THUMBNAIL_SIZES = { small: 160, medium: 320, large: LARGE_THUMBNAIL_SIZE };
// A request that takes longer than this shows placeholders where nothing is listed.
const SKELETON_DELAY = 150;
const SKELETON_ROWS = 8;
const SKELETON_TILES = 12;
const MAX_UPLOAD_FILES = 5000;
// A request that takes longer than this gets a progress panel.
const OPERATION_PANEL_DELAY = 1500;
const OPERATION_POLL_INTERVAL = 1000;
// A cancellation can arrive before the server has registered the operation.
const CANCEL_RETRY_INTERVAL = 500;
const CANCEL_RETRY_LIMIT = 10000;
const SIZE_UNITS = ['B', 'KiB', 'MiB', 'GiB', 'TiB', 'PiB'];
const SETTINGS_PAGE = 'configurationpage?name=filemanagerconfig';
const INVALID_NAME_CHARACTERS = /[/\\]/;

const FILE_KINDS = {
    image: ['jpg', 'jpeg', 'png', 'gif', 'webp', 'bmp', 'avif'],
    video: ['mp4', 'm4v', 'webm', 'mkv', 'mov'],
    audio: ['mp3', 'flac', 'ogg', 'oga', 'opus', 'm4a', 'wav', 'aac'],
    text: ['nfo', 'srt', 'ass', 'ssa', 'vtt', 'sub', 'txt', 'md', 'log', 'json', 'xml', 'csv', 'ini', 'conf', 'cfg',
        'yml', 'yaml', 'm3u', 'm3u8', 'cue', 'lrc']
};

// What icons and kind labels are chosen by; FILE_KINDS above decides what can be opened.
const CATEGORIES = {
    video: { icon: 'movie', extensions: ['mp4', 'm4v', 'mkv', 'webm', 'mov', 'avi', 'ts', 'wmv', 'flv', 'mpg', 'mpeg'] },
    audio: { icon: 'audiotrack', extensions: ['mp3', 'flac', 'ogg', 'oga', 'opus', 'm4a', 'wav', 'aac', 'wma'] },
    image: { icon: 'image', extensions: ['jpg', 'jpeg', 'png', 'gif', 'webp', 'bmp', 'avif', 'svg', 'tif', 'tiff'] },
    subtitles: { icon: 'subtitles', extensions: ['srt', 'ass', 'ssa', 'sub', 'vtt', 'idx', 'sup'] },
    archive: { icon: 'inventory_2', extensions: ['zip', 'rar', '7z', 'tar', 'gz', 'tgz', 'bz2', 'xz'] },
    text: {
        icon: 'description',
        extensions: ['txt', 'nfo', 'log', 'md', 'json', 'xml', 'yml', 'yaml', 'ini', 'conf', 'cfg', 'csv',
            'm3u', 'm3u8', 'cue', 'lrc']
    },
    pdf: { icon: 'picture_as_pdf', extensions: ['pdf'] },
    folder: { icon: 'folder', extensions: [] },
    file: { icon: 'insert_drive_file', extensions: [] }
};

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
    return `${value.toLocaleString(getLocale(), { maximumFractionDigits: digits })} ${SIZE_UNITS[unit]}`;
}

function formatDate(value) {
    return new Date(value).toLocaleString(getLocale());
}

// The kind of preview or editor a file opens in, or null.
function fileKind(entry) {
    const dot = entry.Name.lastIndexOf('.');
    if (entry.IsDirectory || dot < 0) {
        return null;
    }

    const extension = entry.Name.slice(dot + 1).toLowerCase();
    return Object.keys(FILE_KINDS).find((kind) => FILE_KINDS[kind].includes(extension)) ?? null;
}

function entryCategory(entry) {
    if (entry.IsDirectory) {
        return 'folder';
    }

    const dot = entry.Name.lastIndexOf('.');
    const extension = dot < 0 ? '' : entry.Name.slice(dot + 1).toLowerCase();
    return Object.keys(CATEGORIES).find((category) => CATEGORIES[category].extensions.includes(extension)) ?? 'file';
}

function kindLabel(entry) {
    return t(`kind.${entryCategory(entry)}`);
}

// The image shown for a video: one named after it, else the artwork of its folder.
// files maps lower-case names to the files of that folder.
function findSidecar(video, files) {
    const base = video.Name.slice(0, video.Name.lastIndexOf('.')).toLowerCase();
    const names = [`${base}-thumb`, `${base}-poster`, `${base}-fanart`, base,
        'poster', 'folder', 'thumb', 'fanart', 'backdrop'];
    for (const name of names) {
        for (const extension of SIDECAR_EXTENSIONS) {
            const file = files.get(`${name}.${extension}`);
            if (file) {
                return file;
            }
        }
    }

    return null;
}

function parentPath(path) {
    return path.split('/').slice(0, -1).join('/');
}

function baseName(path) {
    return path.slice(path.lastIndexOf('/') + 1);
}

function joinPath(folder, name) {
    return folder && name ? `${folder}/${name}` : folder || name;
}

// crypto.randomUUID only exists in secure contexts, and servers are often reached over plain HTTP.
function createId() {
    if (typeof crypto.randomUUID === 'function') {
        return crypto.randomUUID();
    }

    const bytes = crypto.getRandomValues(new Uint8Array(16));
    bytes[6] = (bytes[6] & 0x0f) | 0x40;
    bytes[8] = (bytes[8] & 0x3f) | 0x80;
    const hex = Array.from(bytes, (byte) => byte.toString(16).padStart(2, '0')).join('');
    return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

// Whether the path is one of the folders among the entries, or lies inside one.
function isWithinFolders(path, entries) {
    return entries.some((entry) => entry.IsDirectory && (path === entry.Path || path.startsWith(`${entry.Path}/`)));
}

// Drops the entries that a folder among them already contains.
function outermostEntries(entries) {
    return entries.filter((entry) => !isWithinFolders(parentPath(entry.Path), entries));
}

// The total size of the files among the entries, or '' when there is none to tell.
function filesSize(entries) {
    const files = entries.filter((entry) => !entry.IsDirectory);
    return files.length > 0 && files.every((entry) => typeof entry.Size === 'number')
        ? formatSize(files.reduce((total, entry) => total + entry.Size, 0))
        : '';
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

function readViewMode() {
    try {
        return localStorage.getItem(VIEW_MODE_KEY) === 'grid' ? 'grid' : 'list';
    } catch {
        // Storage is unavailable: use the default view.
        return 'list';
    }
}

function saveViewMode(mode) {
    try {
        localStorage.setItem(VIEW_MODE_KEY, mode);
    } catch {
        // Remembering the view is optional.
    }
}

function readTileSize() {
    try {
        const saved = localStorage.getItem(TILE_SIZE_KEY);
        return Object.hasOwn(TILE_THUMBNAIL_SIZES, saved) ? saved : 'medium';
    } catch {
        // Storage is unavailable: use the default size.
        return 'medium';
    }
}

function saveTileSize(size) {
    try {
        localStorage.setItem(TILE_SIZE_KEY, size);
    } catch {
        // Remembering the size is optional.
    }
}

function readDetailsShown() {
    let saved = null;
    try {
        saved = localStorage.getItem(DETAILS_KEY);
    } catch {
        // Storage is unavailable: use the default.
    }

    return saved ? saved === 'on' : window.innerWidth >= DETAILS_MIN_WIDTH;
}

function saveDetailsShown(shown) {
    try {
        localStorage.setItem(DETAILS_KEY, shown ? 'on' : 'off');
    } catch {
        // Remembering the panel is optional.
    }
}

// API

function getJson(route, query) {
    return ApiClient.fetch({ url: ApiClient.getUrl(route, query), type: 'GET', dataType: 'json' });
}

function postJson(route, body, query) {
    return ApiClient.ajax({
        type: 'POST',
        url: ApiClient.getUrl(route, query),
        data: JSON.stringify(body),
        contentType: 'application/json',
        dataType: 'json'
    });
}

function sendDelete(route, query) {
    return ApiClient.ajax({ type: 'DELETE', url: ApiClient.getUrl(route, query) });
}

function fetchListing(rootId, path) {
    return getJson('FileManager/Items', path ? { rootId, path } : { rootId });
}

function authorization() {
    return `MediaBrowser Token="${ApiClient.accessToken()}"`;
}

async function requestThumbnail(rootId, path, size) {
    const response = await fetch(ApiClient.getUrl('FileManager/Thumbnails', { rootId, path, size }), {
        headers: { Authorization: authorization() }
    });
    if (!response.ok) {
        throw new Error(`The server returned status ${response.status}.`);
    }

    return response.blob();
}

function trashRoute(id) {
    return `FileManager/Trash/${encodeURIComponent(id)}`;
}

function restoreItem(rootId, id, keepBoth) {
    return ApiClient.ajax({
        type: 'POST',
        url: ApiClient.getUrl(`${trashRoute(id)}/Restore`, { rootId, keepBoth }),
        dataType: 'json'
    });
}

// XMLHttpRequest rather than fetch: it reports upload progress.
function sendFile(request, { rootId, path }, file, keepBoth, onProgress) {
    const query = { rootId, name: file.name, keepBoth };
    if (path) {
        query.path = path;
    }

    return new Promise((resolve, reject) => {
        request.open('POST', ApiClient.getUrl('FileManager/Uploads', query));
        request.setRequestHeader('Authorization', authorization());
        request.setRequestHeader('Content-Type', 'application/octet-stream');
        request.upload.onprogress = (event) => {
            if (event.lengthComputable) {
                onProgress(event.loaded / event.total);
            }
        };
        request.onload = () => {
            if (request.status >= 200 && request.status < 300) {
                resolve(true);
            } else {
                // Same shape as the Response that ApiClient rejects with.
                reject({ status: request.status, json: async () => JSON.parse(request.responseText) });
            }
        };
        request.onerror = () => reject(new Error(t('upload.interrupted')));
        request.onabort = () => reject(new Error(t('upload.cancelled')));
        request.send(file);
    });
}

// Turns a rejected request into an Error carrying the server's error code.
// A response body can be read only once, so callers pass the returned Error on.
async function toProblem(error) {
    if (!error || typeof error.json !== 'function') {
        return error && error.message ? error : new Error(t('error.unreachable'));
    }

    let body = null;
    try {
        body = await error.json();
    } catch {
        // The body is not problem JSON: fall back to the status code.
    }

    const fallback = error.status === 413
        ? t('error.uploadTooLarge')
        : t('error.status', { status: error.status });
    const problem = new Error(describeServerError(body?.title, body?.detail) || body?.title || fallback);
    problem.code = body?.title;
    return problem;
}

async function errorMessage(error) {
    return (await toProblem(error)).message;
}

// DOM helpers

function createElement(tag, className, text) {
    const element = document.createElement(tag);
    if (className) {
        element.className = className;
    }

    if (text !== undefined) {
        element.textContent = text;
    }

    return element;
}

function createIcon(name, extraClass) {
    const icon = createElement('span', `material-icons ${name}`);
    if (extraClass) {
        icon.classList.add(extraClass);
    }

    icon.setAttribute('aria-hidden', 'true');
    return icon;
}

function entryIcon(entry, extraClass) {
    const category = entryCategory(entry);
    const icon = createIcon(CATEGORIES[category].icon, extraClass);
    icon.classList.add(`fmIcon${category[0].toUpperCase()}${category.slice(1)}`);
    return icon;
}

function createPlainButton(text, onClick) {
    const button = createElement('button', 'fmPlainButton', text);
    button.type = 'button';
    button.addEventListener('click', onClick);
    return button;
}

// The custom elements polyfill in jellyfin-web rejects the options
// argument of createElement and upgrades through the attribute instead.
function createRaisedButton(text, primary) {
    const button = createElement('button', primary ? 'raised button-submit' : 'raised');
    button.setAttribute('is', 'emby-button');
    button.type = 'button';
    button.append(createElement('span', '', text));
    return button;
}

function createIconButton(icon, title, label) {
    const button = createElement('button', 'paper-icon-button-light');
    button.setAttribute('is', 'paper-icon-button-light');
    button.type = 'button';
    button.title = title;
    button.setAttribute('aria-label', label);
    button.append(createIcon(icon));
    return button;
}

function createCell(content, className) {
    const cell = createElement('td', className);
    cell.append(content);
    return cell;
}

// Menu placement

// An anchor is where a menu opens: x, and the top and bottom edges it must not cover.
function elementAnchor(element) {
    const box = element.getBoundingClientRect();
    return { x: box.right, top: box.top, bottom: box.bottom, alignRight: true };
}

function pointAnchor(x, y) {
    return { x, top: y, bottom: y, alignRight: false };
}

// Places a fixed menu that is already in the document: below the anchor, else above it,
// and in any case inside the viewport.
function placeMenu(menu, anchor) {
    const viewportWidth = document.documentElement.clientWidth;
    const viewportHeight = window.innerHeight;
    menu.style.maxHeight = `${viewportHeight - 2 * MENU_MARGIN}px`;
    const { width, height } = menu.getBoundingClientRect();
    const clamp = (value, max) => Math.max(MENU_MARGIN, Math.min(value, max - MENU_MARGIN));
    const fitsBelow = anchor.bottom + height <= viewportHeight - MENU_MARGIN;
    const top = fitsBelow ? anchor.bottom : anchor.top - height;
    const left = anchor.alignRight ? anchor.x - width : anchor.x;
    menu.style.left = `${clamp(left, viewportWidth - width)}px`;
    menu.style.top = `${clamp(top, viewportHeight - height)}px`;
}

// Dialogs

let dialogCount = 0;

// Resolves to the value returned by submit() when the primary button is used, or to null.
// beforeClose() may keep the dialog open when the user dismisses it; onClose() always runs.
function openDialog(host, {
    title, content, confirmLabel, cancelLabel = t('common.cancel'), submit, onOpen,
    className, extraActions = [], beforeClose, onClose, dismissOnBackdrop = false
}) {
    // A dialog inside a hidden page would never be shown, nor answered.
    if (host.getClientRects().length === 0) {
        return Promise.resolve(null);
    }

    const opener = document.activeElement;
    const dialog = createElement('dialog', 'fmDialog');
    const form = createElement('form');
    form.noValidate = true;
    const heading = createElement('h3', 'fmDialogTitle', title);
    heading.id = `fmDialogTitle${++dialogCount}`;
    dialog.setAttribute('aria-labelledby', heading.id);
    if (className) {
        dialog.classList.add(className);
    }
    const confirm = createRaisedButton(confirmLabel, true);
    confirm.type = 'submit';
    const cancel = createRaisedButton(cancelLabel, false);
    const actions = createElement('div', 'fmDialogActions');
    actions.append(...extraActions, cancel, confirm);
    form.append(heading, ...content, actions);
    dialog.append(form);

    return new Promise((resolve) => {
        let result = null;
        let dismissing = false;

        async function dismiss() {
            if (dismissing) {
                return;
            }

            dismissing = true;
            if (!beforeClose || await beforeClose()) {
                dialog.close();
            }

            dismissing = false;
        }

        // The padding of the dialog also targets it, so the position tells the backdrop apart.
        const isOnBackdrop = (event) => {
            const box = dialog.getBoundingClientRect();
            return event.target === dialog
                && (event.clientX < box.left || event.clientX > box.right
                    || event.clientY < box.top || event.clientY > box.bottom);
        };

        form.addEventListener('submit', (event) => {
            event.preventDefault();
            const value = submit();
            if (value !== null) {
                result = value;
                dialog.close();
            }
        });
        cancel.addEventListener('click', dismiss);
        // Keeps the shortcuts of jellyfin-web away from the dialog.
        dialog.addEventListener('keydown', (event) => {
            event.stopPropagation();
            if (event.key === 'Escape') {
                event.preventDefault();
                dismiss();
            }
        });
        dialog.addEventListener('cancel', (event) => {
            event.preventDefault();
            dismiss();
        });
        if (dismissOnBackdrop) {
            // A selection dragged out of the dialog must not dismiss it.
            let pressedOnBackdrop = false;
            dialog.addEventListener('pointerdown', (event) => {
                pressedOnBackdrop = isOnBackdrop(event);
            });
            dialog.addEventListener('click', (event) => {
                if (pressedOnBackdrop && isOnBackdrop(event)) {
                    dismiss();
                }
            });
        }

        dialog.addEventListener('close', () => {
            onClose?.();
            dialog.remove();
            if (opener?.isConnected) {
                opener.focus();
            }

            resolve(result);
        });
        host.append(dialog);
        dialog.showModal();
        onOpen?.({ dialog, confirm, cancel });
    });
}

async function confirmAction(host, title, message, confirmLabel) {
    const result = await openDialog(host, {
        title,
        content: [createElement('p', 'fmDialogText', message)],
        confirmLabel,
        submit: () => true
    });
    return result === true;
}

async function askKeepBoth(host, message, declineLabel) {
    const result = await openDialog(host, {
        title: t('conflict.title'),
        content: [createElement('p', 'fmDialogText', message)],
        confirmLabel: t('conflict.keepBoth'),
        cancelLabel: declineLabel,
        submit: () => true
    });
    return result === true;
}

async function withKeepBoth(host, name, declineLabel, send) {
    try {
        return await send(false);
    } catch (error) {
        const problem = await toProblem(error);
        if (problem.code !== 'AlreadyExists') {
            throw problem;
        }

        const message = t('conflict.one', { name });
        return await askKeepBoth(host, message, declineLabel) ? send(true) : null;
    }
}

// selectionLength is the part of the initial name that gets selected.
function promptName(host, { title, confirmLabel, initial = '', selectionLength = 0 }) {
    const label = createElement('label', 'fmField');
    const input = createElement('input');
    input.type = 'text';
    input.value = initial;
    input.autocomplete = 'off';
    label.append(createElement('span', '', t('common.name')), input);
    const message = createElement('p', 'fmDialogError');
    message.id = 'fmNameError';
    message.setAttribute('role', 'alert');
    input.setAttribute('aria-describedby', message.id);
    input.addEventListener('input', () => {
        message.textContent = '';
        input.removeAttribute('aria-invalid');
    });

    return openDialog(host, {
        title,
        content: [label, message],
        confirmLabel,
        submit: () => {
            const name = input.value;
            let problem = '';
            if (!name.trim()) {
                problem = t('name.required');
            } else if (INVALID_NAME_CHARACTERS.test(name)) {
                problem = t('name.invalid');
            }

            if (problem) {
                message.textContent = problem;
                input.setAttribute('aria-invalid', 'true');
                input.focus();
                return null;
            }

            return name;
        },
        onOpen: () => {
            input.focus();
            input.setSelectionRange(0, selectionLength);
        }
    });
}

// Resolves to { permanent } or to null.
function confirmDelete(host, question) {
    const checkbox = createElement('input');
    checkbox.type = 'checkbox';
    const label = createElement('label', 'fmCheck');
    label.append(checkbox, createElement('span', '', t('delete.permanentlyInstead')));

    return openDialog(host, {
        title: t('common.delete'),
        content: [createElement('p', 'fmDialogText', question), label],
        confirmLabel: t('delete.toTrash'),
        submit: () => ({ permanent: checkbox.checked }),
        onOpen: ({ confirm }) => {
            checkbox.addEventListener('change', () => {
                confirm.querySelector('span').textContent = checkbox.checked ? t('delete.permanently') : t('delete.toTrash');
            });
        }
    });
}

// The folder as shown to the user, starting with the name of its root.
function locationLabel(roots, rootId, path) {
    const root = roots.find((candidate) => candidate.Id === rootId);
    return [root ? root.Name : t('common.folder'), ...path.split('/').filter(Boolean)].join(' / ');
}

// Resolves to { rootId, path } or to null. The picker starts at startPath; unchangedPath is the
// folder of that root where the action would do nothing, and check() may refuse a destination.
function pickDestination(host, { roots, rootId, startPath, unchangedPath = null, title, confirmLabel, check }) {
    const label = createElement('label', 'fmField');
    const select = createElement('select');
    select.append(...roots.filter((root) => root.Available).map((root) => {
        const option = createElement('option', '', root.Name);
        option.value = root.Id;
        return option;
    }));
    select.value = rootId;
    label.append(createElement('span', '', t('common.folder')), select);

    const up = createRaisedButton(t('common.up'), false);
    const location = createElement('p', 'fmPickerLocation');
    location.setAttribute('aria-live', 'polite');
    const bar = createElement('div', 'fmPickerBar');
    bar.append(up, location);
    const list = createElement('ul', 'fmPickerList');
    list.setAttribute('aria-label', t('picker.subfolders'));
    const message = createElement('p', 'fmDialogError');
    message.setAttribute('role', 'alert');

    let current = { rootId, path: startPath };
    let loaded = false;
    let requestId = 0;
    let confirmButton = null;

    async function show(destination) {
        const id = ++requestId;
        current = destination;
        loaded = false;
        confirmButton.disabled = true;
        up.disabled = !current.path;
        message.textContent = '';
        location.textContent = locationLabel(roots, current.rootId, current.path);
        list.replaceChildren(createElement('li', 'fmPickerEmpty', t('common.loading')));

        try {
            const result = await fetchListing(current.rootId, current.path);
            if (id !== requestId) {
                return;
            }

            const folders = sortEntries(result.Entries.filter((item) => item.IsDirectory), { key: 'name', ascending: true });
            list.replaceChildren(...folders.map((folder) => {
                const item = createElement('li');
                const button = createPlainButton('', () => show({ rootId: current.rootId, path: folder.Path }));
                button.append(entryIcon(folder), createElement('span', 'fmName', folder.Name));
                item.append(button);
                return item;
            }));
            if (folders.length === 0) {
                list.append(createElement('li', 'fmPickerEmpty', t('picker.noSubfolders')));
            }

            loaded = true;
        } catch (error) {
            const text = await errorMessage(error);
            if (id !== requestId) {
                return;
            }

            list.replaceChildren();
            message.textContent = text;
        }

        confirmButton.disabled = !loaded || (current.rootId === rootId && current.path === unchangedPath);
        // Entering a folder removes the button that had the focus.
        if (!host.contains(document.activeElement) || document.activeElement.disabled) {
            (list.querySelector('button') || (up.disabled ? select : up)).focus();
        }
    }

    select.addEventListener('change', () => show({ rootId: select.value, path: '' }));
    up.addEventListener('click', () => show({ rootId: current.rootId, path: parentPath(current.path) }));

    return openDialog(host, {
        title,
        content: [label, bar, list, message],
        confirmLabel,
        submit: () => {
            const problem = loaded ? check?.(current) : '';
            if (problem) {
                message.textContent = problem;
            }

            return loaded && !problem ? current : null;
        },
        onOpen: ({ confirm }) => {
            confirmButton = confirm;
            show(current);
        }
    });
}

// Media preview and text editor

function releaseMedia(element) {
    if (element instanceof HTMLMediaElement) {
        element.pause();
        element.removeAttribute('src');
        element.load();
    } else {
        element?.removeAttribute('src');
    }
}

// items are the files to move among, starting at index; a single item has no navigation.
function previewFiles(host, { rootId, items, index, download }) {
    const stage = createElement('div', 'fmPreview');
    const message = createElement('p', 'fmDialogError');
    message.setAttribute('role', 'alert');
    const navigable = fileKind(items[index]) === 'image';
    const previous = createRaisedButton(t('preview.previous'), false);
    const next = createRaisedButton(t('preview.next'), false);
    let media = null;
    let heading = null;
    let closeButton = null;
    let downloadButton = null;
    let current = index;
    let requestId = 0;

    async function show(position) {
        const id = ++requestId;
        current = position;
        const entry = items[current];
        const kind = fileKind(entry);
        heading.textContent = entry.Name;
        message.textContent = '';
        previous.disabled = current === 0;
        next.disabled = current === items.length - 1;
        if (document.activeElement === previous && previous.disabled) {
            (next.disabled ? closeButton : next).focus();
        } else if (document.activeElement === next && next.disabled) {
            (previous.disabled ? closeButton : previous).focus();
        }

        releaseMedia(media);
        media = null;
        stage.replaceChildren(createElement('p', 'fmDialogText', t('common.loading')));

        try {
            const { Ticket } = await postJson('FileManager/DownloadTickets', { RootId: rootId, Path: entry.Path, Inline: true });
            if (id !== requestId) {
                return;
            }

            const element = createElement(kind === 'image' ? 'img' : kind);
            if (kind === 'image') {
                element.alt = entry.Name;
            } else {
                element.controls = true;
            }

            element.addEventListener('error', () => {
                // A released element is no longer on the page.
                if (element.isConnected) {
                    stage.replaceChildren(createElement('p', 'fmDialogText', t('preview.unplayable')));
                }
            });
            element.src = ApiClient.getUrl(`FileManager/Downloads/${encodeURIComponent(Ticket)}`);
            media = element;
            stage.replaceChildren(element);
        } catch (error) {
            const text = await errorMessage(error);
            if (id !== requestId) {
                return;
            }

            stage.replaceChildren();
            message.textContent = text;
        }
    }

    function step(offset) {
        const position = current + offset;
        if (position >= 0 && position < items.length) {
            show(position);
        }
    }

    previous.addEventListener('click', () => step(-1));
    next.addEventListener('click', () => step(1));

    return openDialog(host, {
        title: items[index].Name,
        content: [stage, message],
        confirmLabel: t('common.download'),
        cancelLabel: t('common.close'),
        className: 'fmDialogWide',
        extraActions: navigable ? [previous, next] : [],
        dismissOnBackdrop: true,
        submit: () => {
            download(rootId, items[current], downloadButton, (text) => {
                message.textContent = text;
            });
            return null;
        },
        onOpen: ({ dialog, confirm, cancel }) => {
            heading = dialog.querySelector('.fmDialogTitle');
            closeButton = cancel;
            downloadButton = confirm;
            if (navigable) {
                dialog.addEventListener('keydown', (event) => {
                    if (event.key === 'ArrowLeft' || event.key === 'ArrowRight') {
                        event.preventDefault();
                        step(event.key === 'ArrowLeft' ? -1 : 1);
                    }
                });
            }

            show(current);
        },
        onClose: () => {
            requestId++;
            releaseMedia(media);
        }
    });
}

function fetchText(rootId, path) {
    return getJson('FileManager/Text', { rootId, path });
}

// file is the response of GET Text; onSaved() runs after every successful save.
function editText(host, { rootId, entry, file, onSaved }) {
    const label = createElement('label', 'fmField');
    const textarea = createElement('textarea', 'fmEditor');
    textarea.rows = 22;
    textarea.spellcheck = false;
    textarea.wrap = 'off';
    label.append(createElement('span', '', t('editor.content')), textarea);
    const state = createElement('p', 'fmEditorStatus');
    state.setAttribute('role', 'status');
    const message = createElement('p', 'fmDialogError');
    message.setAttribute('role', 'alert');
    const reloadButton = createRaisedButton(t('editor.reload'), false);

    let expectedModified;
    let size;
    let savedText;
    let lineBreak;
    let saving = false;
    let saveButton = null;

    const isDirty = () => textarea.value !== savedText;

    function update() {
        state.textContent = isDirty() ? t('editor.unsavedStatus', { size: formatSize(size) }) : formatSize(size);
        const disabled = saving || !isDirty();
        // A disabled button loses the focus, and Escape would then bypass the dialog's handlers.
        if (disabled && document.activeElement === saveButton) {
            textarea.focus();
        }

        saveButton.disabled = disabled;
    }

    function load(loaded) {
        expectedModified = loaded.Modified;
        size = loaded.Size;
        // A textarea only holds LF, so the original line breaks are restored on save.
        lineBreak = loaded.Content.includes('\r\n') ? '\r\n' : '\n';
        textarea.value = loaded.Content;
        savedText = textarea.value;
        textarea.setSelectionRange(0, 0);
        message.textContent = '';
        reloadButton.hidden = true;
        update();
    }

    async function confirmDiscard() {
        return !isDirty() || confirmAction(host, t('editor.unsavedTitle'), t('editor.discardQuestion'), t('editor.discard'));
    }

    async function save() {
        if (saving || !isDirty()) {
            return;
        }

        const text = textarea.value;
        saving = true;
        message.textContent = '';
        reloadButton.hidden = true;
        update();
        try {
            const saved = await ApiClient.ajax({
                type: 'PUT',
                url: ApiClient.getUrl('FileManager/Text'),
                data: JSON.stringify({
                    RootId: rootId,
                    Path: entry.Path,
                    Content: text.replace(/\n/g, lineBreak),
                    ExpectedModified: expectedModified
                }),
                contentType: 'application/json',
                dataType: 'json'
            });
            expectedModified = saved.Modified;
            size = saved.Size;
            savedText = text;
            onSaved();
        } catch (error) {
            const problem = await toProblem(error);
            const conflict = problem.code === 'Modified';
            message.textContent = conflict ? t('editor.conflict') : problem.message;
            reloadButton.hidden = !conflict;
        } finally {
            saving = false;
            update();
        }
    }

    textarea.addEventListener('input', update);
    reloadButton.addEventListener('click', async () => {
        if (!await confirmDiscard()) {
            return;
        }

        try {
            load(await fetchText(rootId, entry.Path));
            textarea.focus();
        } catch (error) {
            message.textContent = await errorMessage(error);
        }
    });

    return openDialog(host, {
        title: entry.Name,
        content: [label, state, message, reloadButton],
        confirmLabel: t('common.save'),
        cancelLabel: t('common.close'),
        className: 'fmDialogWide',
        dismissOnBackdrop: true,
        beforeClose: confirmDiscard,
        submit: () => {
            save();
            return null;
        },
        onOpen: ({ dialog, confirm }) => {
            saveButton = confirm;
            dialog.addEventListener('keydown', (event) => {
                if ((event.ctrlKey || event.metaKey) && !event.altKey && event.key.toLowerCase() === 's') {
                    event.preventDefault();
                    save();
                }
            });
            load(file);
            textarea.focus();
        }
    });
}

export default function (view) {
    const rootSelect = view.querySelector('.fmRootSelect');
    const upButton = view.querySelector('.fmUp');
    const refreshButton = view.querySelector('.fmRefresh');
    const newFolderButton = view.querySelector('.fmNewFolder');
    const uploadButton = view.querySelector('.fmUploadButton');
    const fileInput = view.querySelector('.fmFileInput');
    const uploadFolderButton = view.querySelector('.fmUploadFolderButton');
    const folderInput = view.querySelector('.fmFolderInput');
    const operationList = view.querySelector('.fmOperations');
    const trashButton = view.querySelector('.fmTrashToggle');
    const emptyTrashButton = view.querySelector('.fmEmptyTrash');
    const breadcrumb = view.querySelector('.fmBreadcrumb');
    const scanButton = view.querySelector('.fmScan');
    const searchForm = view.querySelector('.fmSearch');
    const searchInput = view.querySelector('.fmSearchInput');
    const searchButton = view.querySelector('.fmSearchButton');
    const searchHeader = view.querySelector('.fmSearchHeader');
    const searchTitle = view.querySelector('.fmSearchTitle');
    const searchNote = view.querySelector('.fmSearchNote');
    const searchClear = view.querySelector('.fmSearchClear');
    const viewList = view.querySelector('.fmViewList');
    const viewGrid = view.querySelector('.fmViewGrid');
    const viewSwitch = view.querySelector('.fmViewSwitch');
    const sortGroup = view.querySelector('.fmSortGroup');
    const sortSelect = view.querySelector('.fmSortSelect');
    const sortDirection = view.querySelector('.fmSortDirection');
    const detailsToggle = view.querySelector('.fmDetailsToggle');
    const tileSizeControl = view.querySelector('.fmTileSize');
    const tileSizeSelect = view.querySelector('.fmTileSizeSelect');
    const details = view.querySelector('.fmDetails');
    const countText = view.querySelector('.fmCount');
    const spaceText = view.querySelector('.fmSpace');
    const grid = view.querySelector('.fmGrid');
    const locationHeader = view.querySelector('.fmLocationColumn');
    const errorBox = view.querySelector('.fmError');
    const notice = view.querySelector('.fmNotice');
    const uploadPanel = view.querySelector('.fmUploadPanel');
    const uploadText = view.querySelector('.fmUploadText');
    const uploadProgress = view.querySelector('.fmUploadProgress');
    const uploadCancel = view.querySelector('.fmUploadCancel');
    const dropZone = view.querySelector('.fmDropZone');
    const status = view.querySelector('.fmStatus');
    const skeleton = view.querySelector('.fmSkeleton');
    const emptyBox = view.querySelector('.fmEmpty');
    const table = view.querySelector('.fmFiles');
    const body = table.querySelector('tbody');
    const sortHeaders = Array.from(table.querySelectorAll('th[data-sort]'));
    const trashNote = view.querySelector('.fmTrashNote');
    const trashTable = view.querySelector('.fmTrash');
    const trashBody = trashTable.querySelector('tbody');
    const selectAll = table.querySelector('.fmSelectAll');
    const selectionBar = view.querySelector('.fmSelectionBar');
    const selectionText = view.querySelector('.fmSelectionText');
    const selectionStatus = view.querySelector('.fmSelectionStatus');
    const selectionZip = view.querySelector('.fmSelectionZip');
    // Dragging would take the long press away from touch screens, which opens the menu there.
    const canDrag = !window.matchMedia('(hover: none)').matches;
    const isMac = navigator.platform.startsWith('Mac');

    const sort = { key: 'name', ascending: true };
    let viewMode = readViewMode();
    let detailsShown = readDetailsShown();
    let tileSize = readTileSize();
    // Set when there is no folder to show, with the roots saying why.
    let noRootsShown = false;
    // What the empty state on the page was built for.
    let emptyKey = '';
    let skeletonTimer = null;
    // What the details panel last described, so only a change is animated.
    let detailsKey = '';
    // The path of the entry the details panel describes.
    let currentKey = null;
    let spaceRequestId = 0;
    // The folder whose free space is on the page.
    let spaceKey = null;
    // Object URLs of thumbnails, pending or resolved, kept until the page is hidden.
    const thumbnailCache = new Map();
    // What each thumbnail box of the current grid shows, and the visible ones still to load.
    const thumbnailSources = new WeakMap();
    const thumbnailQueue = [];
    let thumbnailObserver = null;
    let thumbnailRequests = 0;
    // Raised whenever the grid is discarded, so late responses are ignored.
    let thumbnailGeneration = 0;
    let thumbnailFailureLogged = false;
    let roots = [];
    let listing = null;
    // The folder last asked for; in the trash view only its root matters.
    let target = null;
    // The search last asked for, and the results on the page; both belong to the listed folder.
    let searchRequest = null;
    let results = null;
    let trashMode = false;
    let trashItems = null;
    // Only the latest request may update the page.
    let requestId = 0;
    let activeUpload = null;
    // The long requests that are still being followed.
    const operations = new Set();
    const canPickFolders = 'webkitdirectory' in folderInput;
    let closeMenu = null;
    // Paths of the selected entries of the folder or search results on the page.
    const selection = new Set();
    // A range runs from the anchor to its end, on top of what was selected when the anchor was set.
    let rangeAnchor = null;
    let rangeEnd = null;
    let rangeBase = new Set();
    let announcedCount = 0;
    let groupBusy = false;
    // The entries being dragged from the listing, with the id of the drag, and the highlighted drop target.
    let dragState = null;
    let dropElement = null;
    // Set while Ctrl/Cmd+Space has toggled an entry, so releasing Space activates nothing.
    let spaceToggled = false;

    function showError(message) {
        errorBox.textContent = message;
        errorBox.hidden = !message;
    }

    function showNotice(message) {
        notice.textContent = message;
    }

    function updateToolbar() {
        upButton.hidden = trashMode;
        newFolderButton.hidden = trashMode;
        uploadButton.hidden = trashMode;
        uploadFolderButton.hidden = trashMode || !canPickFolders;
        breadcrumb.hidden = trashMode;
        emptyTrashButton.hidden = !trashMode;
        searchForm.hidden = trashMode;
        viewSwitch.hidden = trashMode;
        sortGroup.hidden = trashMode;
        detailsToggle.hidden = trashMode;
        tileSizeControl.hidden = trashMode || viewMode !== 'grid';
        tileSizeSelect.value = tileSize;
        grid.classList.toggle('fmGridSmall', tileSize === 'small');
        grid.classList.toggle('fmGridLarge', tileSize === 'large');
        viewList.setAttribute('aria-pressed', String(viewMode !== 'grid'));
        viewGrid.setAttribute('aria-pressed', String(viewMode === 'grid'));
        detailsToggle.setAttribute('aria-pressed', String(detailsShown));
        searchInput.disabled = !listing;
        searchButton.disabled = !listing;
        upButton.disabled = !listing?.Path;
        newFolderButton.disabled = !listing;
        uploadButton.disabled = !listing || activeUpload !== null;
        uploadFolderButton.disabled = uploadButton.disabled;
        const emptyUpload = emptyBox.querySelector('[data-action="upload"]');
        if (emptyUpload) {
            emptyUpload.disabled = uploadButton.disabled;
        }

        trashButton.disabled = !target;
        const icon = trashButton.querySelector('.material-icons');
        icon.classList.toggle('delete', !trashMode);
        icon.classList.toggle('arrow_back', trashMode);
        trashButton.title = trashMode ? t('trash.back') : t('toolbar.trash');
        trashButton.setAttribute('aria-label', trashButton.title);
    }

    // The element that holds the entries of the folder or of the search results.
    function entryList() {
        return viewMode === 'grid' ? grid : body;
    }

    function setLoading(loading) {
        const listingView = viewMode === 'grid' ? grid : table;
        (trashMode ? trashTable : listingView).setAttribute('aria-busy', String(loading));
        dropZone.setAttribute('aria-busy', String(loading));
        emptyTrashButton.disabled = loading || !trashItems?.length;
        status.textContent = loading ? t('common.loading') : '';
        if (!loading) {
            hideSkeleton();
            renderEmpty();
        } else if (skeletonTimer === null && skeleton.hidden) {
            skeletonTimer = setTimeout(showSkeleton, SKELETON_DELAY);
        }

        renderCount();
    }

    function createPlaceholder(className, parts) {
        const item = createElement('div', className);
        item.append(...parts.map((part) => createElement('div', `fmSkeletonBlock ${part}`)));
        return item;
    }

    // Only where nothing is listed: what is on the page stays until the response arrives.
    function showSkeleton() {
        skeletonTimer = null;
        // Replacing an empty state that holds the focus would lose it.
        if (!table.hidden || !grid.hidden || !trashTable.hidden || emptyBox.contains(document.activeElement)) {
            return;
        }

        const tiles = !trashMode && viewMode === 'grid';
        skeleton.classList.toggle('fmSkeletonGrid', tiles);
        skeleton.classList.toggle('fmGridSmall', tiles && tileSize === 'small');
        skeleton.classList.toggle('fmGridLarge', tiles && tileSize === 'large');
        skeleton.replaceChildren(...Array.from({ length: tiles ? SKELETON_TILES : SKELETON_ROWS }, () => (tiles
            ? createPlaceholder('fmSkeletonTile', ['fmSkeletonThumb', 'fmSkeletonText'])
            : createPlaceholder('fmSkeletonRow', ['fmSkeletonIcon', 'fmSkeletonText']))));
        skeleton.hidden = false;
        clearEmpty();
        // The skeleton says it to the eyes; the text stays for screen readers.
        status.classList.add('fmHidden');
    }

    function stopSkeletonTimer() {
        clearTimeout(skeletonTimer);
        skeletonTimer = null;
    }

    function hideSkeleton() {
        stopSkeletonTimer();
        skeleton.hidden = true;
        skeleton.replaceChildren();
        status.classList.remove('fmHidden');
    }

    function emptyState() {
        if (noRootsShown) {
            return roots.length === 0 ? 'noRoots' : 'unavailable';
        }

        if (trashMode) {
            return trashItems?.length === 0 ? 'trash' : null;
        }

        if (results) {
            return results.Entries.length === 0 ? 'search' : null;
        }

        return listing?.Entries.length === 0 ? 'folder' : null;
    }

    function createEmptyButton(action, text, onClick, primary) {
        const button = createRaisedButton(text, primary);
        button.dataset.action = action;
        button.addEventListener('click', onClick);
        return button;
    }

    function createEmptyContent(state) {
        const settingsButton = () => createEmptyButton(
            'settings', t('roots.openSettings'), () => Dashboard.navigate(SETTINGS_PAGE), true);
        const [icon, title, hint, buttons] = {
            folder: () => {
                const upload = createEmptyButton('upload', t('toolbar.uploadFiles'), () => fileInput.click(), true);
                upload.disabled = uploadButton.disabled;
                const newFolder = createEmptyButton('newFolder', t('toolbar.newFolder'), createFolder);
                return ['folder_open', t('status.folderEmpty'), t('empty.folderHint'), [upload, newFolder]];
            },
            search: () => ['search_off', t('status.noResults'), t('empty.searchHint'),
                [createEmptyButton('clear', t('search.clear'), closeSearch)]],
            trash: () => ['delete_outline', t('status.trashEmpty'), t('empty.trashHint'), []],
            noRoots: () => ['settings', t('roots.none'), t('empty.rootsHint'), [settingsButton()]],
            unavailable: () => ['cloud_off', t('roots.noneAvailable'), t('empty.unavailableHint'), [settingsButton()]]
        }[state]();
        const nodes = [
            createIcon(icon, 'fmEmptyIcon'),
            createElement('p', 'fmEmptyTitle', title),
            createElement('p', 'fmEmptyHint', hint)
        ];
        if (buttons.length > 0) {
            const actions = createElement('div', 'fmEmptyActions');
            actions.append(...buttons);
            nodes.push(actions);
        }

        return nodes;
    }

    function clearEmpty() {
        emptyKey = '';
        emptyBox.replaceChildren();
    }

    // Keeps the block while it still applies, so its buttons do not lose the focus.
    function renderEmpty() {
        const state = emptyState();
        if (!state) {
            clearEmpty();
            return;
        }

        const key = `${state} ${getLocale()}`;
        if (key !== emptyKey) {
            emptyKey = key;
            emptyBox.replaceChildren(...createEmptyContent(state));
        }
    }

    function renderCount() {
        let text = '';
        if (trashMode) {
            text = trashItems ? tn('items', trashItems.length) : '';
        } else if (results) {
            text = tn('results', results.Entries.length);
        } else if (listing) {
            text = tn('items', listing.Entries.length);
        }

        countText.textContent = text;
    }

    function shownEntries() {
        return (results ?? listing).Entries;
    }

    function showEntryList(shown) {
        table.hidden = !shown || viewMode === 'grid';
        grid.hidden = !shown || viewMode !== 'grid';
    }

    function beginRequest(keepMessages) {
        if (!keepMessages) {
            showError('');
            showNotice('');
        }

        setLoading(true);
        return ++requestId;
    }

    async function fail(error, id) {
        const message = await errorMessage(error);
        if (id !== requestId) {
            return;
        }

        if (!trashMode) {
            target = listing ? { rootId: listing.RootId, path: listing.Path } : null;
            searchRequest = results && { rootId: results.RootId, path: results.Path, query: results.Query };
            showEntryList(Boolean(listing) && shownEntries().length > 0);
            renderDetails();
        }

        rootSelect.value = target ? target.rootId : '';
        updateToolbar();
        setLoading(false);
        showError(message);
    }

    // Runs a change requested by the user. The request resolves to null when nothing was done.
    async function perform(control, request) {
        showError('');
        showNotice('');
        control.disabled = true;
        let outcome = null;
        try {
            outcome = await request();
        } catch (error) {
            const problem = await toProblem(error);
            if (problem.code === 'Cancelled') {
                showNotice(t('operation.cancelled'));
                // The folder may have changed before the request stopped.
                outcome = {};
            } else {
                showError(problem.message);
            }
        } finally {
            control.disabled = false;
            if (document.activeElement === document.body && control.isConnected) {
                control.focus();
            }
        }

        if (outcome) {
            await refresh(outcome.focusKey);
        }
    }

    // A progress panel for a long request, or for a group of them sent one after another.
    function createOperation(label, total = 1) {
        const panel = createElement('div', 'fmUploadPanel fmOperationPanel');
        const title = createElement('p', 'fmUploadText', label);
        title.setAttribute('role', 'status');
        const current = createElement('p', 'fmOperationName');
        const progress = createElement('progress', 'fmUploadProgress');
        progress.max = 1;
        progress.setAttribute('aria-label', label);
        const detail = createElement('span', 'fmOperationDetail');
        const cancelButton = createRaisedButton(t('common.cancel'), false);
        panel.append(title, current, progress, detail, cancelButton);
        panel.hidden = true;
        operationList.append(panel);

        let operationId = null;
        let pollTimer = null;
        // Raised whenever polling stops, so late responses are ignored.
        let pollGeneration = 0;

        function render(status) {
            current.textContent = status?.CurrentName ?? '';
            let value = null;
            let text = '';
            if (status && status.BytesTotal !== null) {
                value = status.BytesTotal > 0 ? status.BytesDone / status.BytesTotal : 0;
                text = t('operation.progress', { done: formatSize(status.BytesDone), total: formatSize(status.BytesTotal) });
            } else if (status && status.ItemsTotal !== null) {
                value = status.ItemsTotal > 0 ? status.ItemsDone / status.ItemsTotal : 0;
                text = tn('operation.items', status.ItemsTotal, { done: status.ItemsDone.toLocaleString(getLocale()) });
            } else if (status) {
                text = status.BytesDone > 0 ? formatSize(status.BytesDone) : tn('items', status.ItemsDone);
            }

            if (value === null) {
                progress.removeAttribute('value');
            } else {
                progress.value = Math.min(value, 1);
            }

            detail.textContent = text;
        }

        function stopPolling() {
            pollGeneration++;
            clearTimeout(pollTimer);
        }

        async function poll(generation) {
            let status = null;
            try {
                status = await getJson(`FileManager/Operations/${operationId}`);
            } catch (error) {
                // 404: not started yet, or already over. Anything else ends the polling;
                // the request itself reports its outcome.
                if (error?.status !== 404) {
                    return;
                }
            }

            if (generation !== pollGeneration) {
                return;
            }

            if (status) {
                render(status);
            }

            pollTimer = setTimeout(() => poll(generation), OPERATION_POLL_INTERVAL);
        }

        function startPolling() {
            stopPolling();
            if (operationId) {
                const generation = pollGeneration;
                pollTimer = setTimeout(() => poll(generation), OPERATION_POLL_INTERVAL);
            }
        }

        const operation = {
            cancelled: false,
            pause: stopPolling,
            resume: startPolling,
            // send(operationId) makes the request; index is its position in a group.
            async run(send, index = 0) {
                title.textContent = total > 1
                    ? t('operation.group', { label, index: index + 1, total })
                    : label;
                render(null);
                operationId = createId();
                const showTimer = setTimeout(() => {
                    panel.hidden = false;
                }, OPERATION_PANEL_DELAY);
                startPolling();
                try {
                    return await send(operationId);
                } finally {
                    clearTimeout(showTimer);
                    operationId = null;
                    stopPolling();
                }
            },
            close() {
                const hadFocus = panel.contains(document.activeElement);
                stopPolling();
                panel.remove();
                operations.delete(operation);
                if (hadFocus) {
                    focusListing();
                }
            }
        };
        // Resolves to false when the request is still running and the server could not be told.
        async function requestCancel() {
            const id = operationId;
            const deadline = Date.now() + CANCEL_RETRY_LIMIT;
            while (id && operationId === id) {
                try {
                    await sendDelete(`FileManager/Operations/${id}`);
                    return true;
                } catch (error) {
                    // 404: the server does not know the operation yet.
                    if (error?.status !== 404 || Date.now() >= deadline) {
                        return operationId !== id;
                    }
                }

                await new Promise((resolve) => {
                    setTimeout(resolve, CANCEL_RETRY_INTERVAL);
                });
            }

            return true;
        }

        cancelButton.addEventListener('click', async () => {
            const text = cancelButton.querySelector('span');
            operation.cancelled = true;
            cancelButton.disabled = true;
            text.textContent = t('operation.cancelling');
            // The button can then be used again.
            if (!await requestCancel()) {
                cancelButton.disabled = false;
                text.textContent = t('common.cancel');
            }
        });
        operations.add(operation);
        return operation;
    }

    // Follows a single long request.
    async function runOperation(label, send) {
        const operation = createOperation(label);
        try {
            return await operation.run(send);
        } finally {
            operation.close();
        }
    }

    // Asks for a ticket and lets the browser fetch what it grants through a temporary link.
    async function saveFile({ ticketRoute, fileRoute, rootId, path, paths, name }, button, report) {
        report('');
        button.disabled = true;
        try {
            const { Ticket } = await postJson(ticketRoute, { RootId: rootId, Path: path, Paths: paths });
            const link = document.createElement('a');
            link.href = ApiClient.getUrl(`${fileRoute}/${encodeURIComponent(Ticket)}`);
            link.download = name;
            view.append(link);
            link.click();
            link.remove();
        } catch (error) {
            report(await errorMessage(error));
        } finally {
            button.disabled = false;
            if (document.activeElement === document.body && button.isConnected) {
                button.focus();
            }
        }
    }

    function download(rootId, entry, button, report = showError) {
        return saveFile({
            ticketRoute: 'FileManager/DownloadTickets',
            fileRoute: 'FileManager/Downloads',
            rootId,
            path: entry.Path,
            name: entry.Name
        }, button, report);
    }

    function downloadZip(rootId, entry, button) {
        return saveFile({
            ticketRoute: 'FileManager/ArchiveTickets',
            fileRoute: 'FileManager/Archives',
            rootId,
            path: entry.Path,
            name: `${entry.Name}.zip`
        }, button, showError);
    }

    // The archive is named like the server names it: after the folder that holds all entries.
    function downloadSelection(button) {
        const rootId = listing.RootId;
        const paths = outermostEntries(selectedEntries()).map((entry) => entry.Path);
        const common = paths.map(parentPath).reduce((shared, folder) => {
            let candidate = shared;
            while (candidate && folder !== candidate && !folder.startsWith(`${candidate}/`)) {
                candidate = parentPath(candidate);
            }

            return candidate;
        });
        const folderName = baseName(common) || roots.find((root) => root.Id === rootId)?.Name;
        return saveFile({
            ticketRoute: 'FileManager/ArchiveTickets',
            fileRoute: 'FileManager/Archives',
            rootId,
            paths,
            name: `${folderName || t('common.folder')}.zip`
        }, button, showError);
    }

    // Disabling or re-rendering the control that opened a dialog loses the focus.
    function restoreRowFocus(path) {
        if (document.activeElement !== document.body) {
            return;
        }

        const row = Array.from(entryList().children).find((candidate) => candidate.dataset.key === path);
        row?.querySelector('.fmRowFocus').focus();
    }

    async function openPreview(entry, rootId) {
        const isImage = fileKind(entry) === 'image';
        const items = isImage
            ? sortEntries(shownEntries(), sort).filter((item) => fileKind(item) === 'image')
            : [entry];
        const index = items.findIndex((item) => item.Path === entry.Path);
        await previewFiles(view, { rootId, items, index, download });
        restoreRowFocus(entry.Path);
    }

    async function openEditor(entry, rootId, control) {
        showError('');
        control.disabled = true;
        let file;
        try {
            file = await fetchText(rootId, entry.Path);
        } catch (error) {
            showError(await errorMessage(error));
            return;
        } finally {
            control.disabled = false;
            if (document.activeElement === document.body && control.isConnected) {
                control.focus();
            }
        }

        await editText(view, { rootId, entry, file, onSaved: () => refresh() });
        restoreRowFocus(entry.Path);
    }

    function openFile(entry, rootId, control) {
        return fileKind(entry) === 'text' ? openEditor(entry, rootId, control) : openPreview(entry, rootId);
    }

    async function createFolder() {
        const { RootId, Path } = listing;
        const name = await promptName(view, { title: t('toolbar.newFolder'), confirmLabel: t('common.create') });
        if (name === null) {
            return;
        }

        await perform(newFolderButton, async () => {
            const created = await postJson('FileManager/Folders', { RootId, Path, Name: name });
            return { focusKey: created.Path };
        });
    }

    async function renameEntry(entry, rootId, control) {
        const dot = entry.Name.lastIndexOf('.');
        const name = await promptName(view, {
            title: t('common.rename'),
            confirmLabel: t('common.rename'),
            initial: entry.Name,
            selectionLength: !entry.IsDirectory && dot > 0 ? dot : entry.Name.length
        });
        if (name === null || name === entry.Name) {
            return;
        }

        await perform(control, async () => {
            const renamed = await postJson('FileManager/Items/Rename', { RootId: rootId, Path: entry.Path, NewName: name });
            return { focusKey: renamed.Path };
        });
    }

    async function transferEntry(entry, rootId, control, move) {
        const startPath = parentPath(entry.Path);
        const destination = await pickDestination(view, {
            roots,
            rootId,
            startPath,
            unchangedPath: move ? startPath : null,
            title: move ? t('move.title', { name: entry.Name }) : t('copy.title', { name: entry.Name }),
            confirmLabel: move ? t('move.here') : t('copy.here')
        });
        if (!destination) {
            return;
        }

        const label = move ? t('operation.moving', { name: entry.Name }) : t('operation.copying', { name: entry.Name });
        await perform(control, async () => {
            const result = await withKeepBoth(view, entry.Name, t('common.cancel'), (keepBoth) =>
                runOperation(label, (operationId) => postJson(`FileManager/Items/${move ? 'Move' : 'Copy'}`, {
                    RootId: rootId,
                    Path: entry.Path,
                    DestinationRootId: destination.rootId,
                    DestinationPath: destination.path,
                    KeepBoth: keepBoth
                }, { operationId })));
            if (!result) {
                return null;
            }

            if (result.SkippedLinks > 0) {
                showNotice(tn('linksSkipped', result.SkippedLinks));
            }

            return {};
        });
    }

    async function extractEntry(entry, rootId, control) {
        const destination = await pickDestination(view, {
            roots,
            rootId,
            startPath: parentPath(entry.Path),
            title: t('extract.title', { name: entry.Name }),
            confirmLabel: t('extract.here')
        });
        if (!destination) {
            return;
        }

        await perform(control, async () => {
            const folderName = entry.Name.slice(0, entry.Name.lastIndexOf('.'));
            const label = t('operation.extracting', { name: entry.Name });
            let result;
            try {
                result = await withKeepBoth(view, folderName, t('common.cancel'), (keepBoth) => {
                    showNotice(label);
                    return runOperation(label, (operationId) => postJson('FileManager/Archives/Extract', {
                        RootId: rootId,
                        Path: entry.Path,
                        DestinationRootId: destination.rootId,
                        DestinationPath: destination.path,
                        KeepBoth: keepBoth
                    }, { operationId }));
                });
            } finally {
                showNotice('');
            }

            if (!result) {
                return null;
            }

            if (result.SkippedLinks > 0) {
                showNotice(tn('linksSkipped', result.SkippedLinks));
            }

            return {};
        });
    }

    function scanLibraries() {
        return perform(scanButton, async () => {
            await ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl('FileManager/LibraryScan') });
            showNotice(t('scan.queued'));
            return null;
        });
    }

    async function deleteEntry(entry, rootId, control) {
        const choice = await confirmDelete(view, t('delete.question', { name: entry.Name }));
        if (!choice) {
            return;
        }

        const remove = (permanent) => sendDelete('FileManager/Items', { rootId, path: entry.Path, permanent });
        await perform(control, async () => {
            try {
                await remove(choice.permanent);
            } catch (error) {
                const problem = await toProblem(error);
                if (problem.code !== 'TrashUnavailable') {
                    throw problem;
                }

                const confirmed = await confirmAction(
                    view,
                    t('delete.trashUnavailableTitle'),
                    `${problem.message} ${t('delete.permanentQuestion', { name: entry.Name })}`,
                    t('delete.permanently'));
                if (!confirmed) {
                    return null;
                }

                await remove(true);
            }

            return {};
        });
    }

    async function restore(item, rootId, control) {
        await perform(control, async () => {
            const result = await withKeepBoth(view, item.Name, t('common.cancel'), (keepBoth) =>
                restoreItem(rootId, item.Id, keepBoth));
            return result ? {} : null;
        });
    }

    async function deleteTrashItem(item, rootId, control) {
        const confirmed = await confirmAction(
            view,
            t('delete.permanently'),
            t('delete.permanentQuestion', { name: item.Name }),
            t('delete.permanently'));
        if (!confirmed) {
            return;
        }

        await perform(control, async () => {
            await sendDelete(trashRoute(item.Id), { rootId });
            return {};
        });
    }

    async function emptyTrash() {
        const { rootId } = target;
        const confirmed = await confirmAction(
            view,
            t('trash.empty'),
            t('trash.emptyQuestion'),
            t('trash.empty'));
        if (!confirmed) {
            return;
        }

        await perform(emptyTrashButton, async () => {
            await sendDelete('FileManager/Trash', { rootId });
            return {};
        });
    }

    // folderPath defaults to the listed folder.
    function uploadFiles(files, folderPath) {
        if (files.length === 0) {
            return Promise.resolve();
        }

        return runUpload(folderPath, async () => ({
            folders: [],
            files: files.map((file) => ({ folder: '', file }))
        }));
    }

    // The files of a folder picker, with the folders that hold them.
    function uploadPickedFolder(files) {
        if (files.length === 0) {
            return Promise.resolve();
        }

        return runUpload(undefined, async () => {
            const folders = new Set();
            const planned = files.map((file) => {
                const folder = parentPath(file.webkitRelativePath);
                const segments = folder.split('/').filter(Boolean);
                segments.forEach((segment, index) => folders.add(segments.slice(0, index + 1).join('/')));
                return { folder, file };
            });
            return { folders: [...folders], files: planned };
        });
    }

    // Walks dropped folders. Returns null when there is too much, or when cancelled.
    async function readDroppedEntries(upload, entries, looseFiles) {
        const plan = { folders: [], files: looseFiles.map((file) => ({ folder: '', file })) };
        const isOver = () => upload.cancelled
            || plan.files.length > MAX_UPLOAD_FILES || plan.folders.length > MAX_UPLOAD_FILES;

        async function walk(entry, folder) {
            if (isOver()) {
                return;
            }

            const path = joinPath(folder, entry.name);
            try {
                if (entry.isFile) {
                    const file = await new Promise((resolve, reject) => entry.file(resolve, reject));
                    plan.files.push({ folder, file });
                    return;
                }

                plan.folders.push(path);
                const reader = entry.createReader();
                // A reader returns a folder in batches; an empty one ends it.
                for (;;) {
                    const children = await new Promise((resolve, reject) => reader.readEntries(resolve, reject));
                    if (children.length === 0 || isOver()) {
                        return;
                    }

                    for (const child of children) {
                        await walk(child, path);
                    }
                }
            } catch {
                upload.failures.push(`${path}: ${t('upload.unreadable')}`);
            }
        }

        for (const entry of entries) {
            await walk(entry, '');
        }

        return plan;
    }

    function reportUploadFailures(failures) {
        if (failures.length === 0) {
            return;
        }

        const lines = failures.slice(0, MAX_REPORTED_NAMES);
        if (failures.length > MAX_REPORTED_NAMES) {
            lines.push(tn('upload.moreFailures', failures.length - MAX_REPORTED_NAMES));
        }

        showError(lines.join('\n'));
    }

    // Creates the folders, parents first. Returns the server path of each one that can receive files.
    async function createUploadFolders(upload, destination, folders) {
        const targets = new Map([['', destination.path]]);
        const depth = (path) => path.split('/').length;
        const ordered = [...folders].sort((a, b) => depth(a) - depth(b));
        for (const [index, folder] of ordered.entries()) {
            if (upload.cancelled) {
                break;
            }

            const parent = targets.get(parentPath(folder));
            // A folder whose parent could not be created has been reported with it.
            if (parent === undefined) {
                continue;
            }

            const name = baseName(folder);
            uploadText.textContent = t('upload.creatingFolders', { index: index + 1, total: ordered.length });
            uploadProgress.value = index / ordered.length;
            try {
                const created = await postJson('FileManager/Folders', {
                    RootId: destination.rootId,
                    Path: parent,
                    Name: name
                });
                targets.set(folder, created.Path);
            } catch (error) {
                const problem = await toProblem(error);
                if (problem.code === 'AlreadyExists') {
                    // Merges into the folder that is there.
                    targets.set(folder, joinPath(parent, name));
                } else {
                    upload.failures.push(`${folder}: ${problem.message}`);
                    reportUploadFailures(upload.failures);
                }
            }
        }

        return targets;
    }

    // Sends the files one at a time, asking once about the names that are taken.
    async function sendUploads(upload, rootId, items) {
        const conflicts = [];

        async function attempt(queue, keepBoth) {
            for (const [index, item] of queue.entries()) {
                if (upload.cancelled) {
                    break;
                }

                const { name } = item.file;
                uploadText.textContent = t('upload.uploading', { name, index: index + 1, total: queue.length });
                try {
                    upload.request = new XMLHttpRequest();
                    uploadProgress.value = 0;
                    await sendFile(upload.request, { rootId, path: item.path }, item.file, keepBoth, (fraction) => {
                        uploadProgress.value = fraction;
                    });
                } catch (error) {
                    const problem = await toProblem(error);
                    if (upload.cancelled) {
                        break;
                    }

                    if (!keepBoth && problem.code === 'AlreadyExists') {
                        conflicts.push(item);
                    } else {
                        upload.failures.push(`${item.label}: ${problem.message}`);
                        reportUploadFailures(upload.failures);
                    }
                }
            }
        }

        await attempt(items, false);
        if (conflicts.length > 0 && !upload.cancelled) {
            const message = conflicts.length === 1
                ? t('conflict.one', { name: conflicts[0].file.name })
                : tn('conflict.many', conflicts.length);
            if (await askKeepBoth(view, message, t('conflict.skip'))) {
                await attempt(conflicts, true);
            }
        }
    }

    // plan() resolves to the folders (relative paths) and files to upload, or to null.
    async function runUpload(folderPath, plan) {
        if (!listing || trashMode) {
            return;
        }

        if (activeUpload) {
            showNotice(t('upload.busy'));
            return;
        }

        const destination = { rootId: listing.RootId, path: folderPath ?? listing.Path };
        const upload = { cancelled: false, request: null, failures: [] };
        activeUpload = upload;
        showError('');
        showNotice('');
        uploadText.textContent = t('upload.reading');
        uploadProgress.value = 0;
        uploadPanel.hidden = false;
        updateToolbar();

        try {
            const planned = await plan(upload);
            if (planned && !upload.cancelled) {
                if (planned.files.length > MAX_UPLOAD_FILES || planned.folders.length > MAX_UPLOAD_FILES) {
                    upload.failures.push(t('upload.tooMany', { max: MAX_UPLOAD_FILES.toLocaleString(getLocale()) }));
                } else {
                    const targets = await createUploadFolders(upload, destination, planned.folders);
                    const items = planned.files
                        .filter(({ folder }) => targets.has(folder))
                        .map(({ folder, file }) => ({
                            path: targets.get(folder),
                            file,
                            label: joinPath(folder, file.name)
                        }));
                    const skipped = planned.files.length - items.length;
                    if (skipped > 0) {
                        upload.failures.push(tn('upload.skippedFiles', skipped));
                    }

                    await sendUploads(upload, destination.rootId, items);
                }
            }
        } finally {
            const hadFocus = uploadPanel.contains(document.activeElement);
            activeUpload = null;
            uploadPanel.hidden = true;
            updateToolbar();
            if (hadFocus) {
                uploadButton.focus();
            }
        }

        reportUploadFailures(upload.failures);
        await refresh();
    }

    // Selection

    function selectedEntries() {
        return sortEntries(shownEntries(), sort).filter((entry) => selection.has(entry.Path));
    }

    function shownKeys() {
        return Array.from(entryList().children, (item) => item.dataset.key);
    }

    function primaryControl(item) {
        return item.querySelector('button.fmName, .fmTileMain') ?? item.querySelector('.fmRowFocus');
    }

    function renderSelection() {
        const count = selection.size;
        [...body.children, ...grid.children].forEach((item) => {
            const selected = selection.has(item.dataset.key);
            if (selected) {
                item.setAttribute('aria-selected', 'true');
            } else {
                item.removeAttribute('aria-selected');
            }

            item.querySelector('.fmSelect').checked = selected;
        });
        grid.classList.toggle('fmSelecting', count > 0);
        selectAll.checked = count > 0 && count === entryList().children.length;
        selectAll.indeterminate = count > 0 && !selectAll.checked;
        selectionBar.hidden = count === 0;
        selectionZip.hidden = count < 2;
        const size = count > 0 ? filesSize(selectedEntries()) : '';
        selectionText.textContent = size
            ? tn('selection.countSize', count, { size })
            : tn('selection.count', count);
        if (count !== announcedCount) {
            announcedCount = count;
            selectionStatus.textContent = tn('selection.count', count);
        }
    }

    function selectionChanged() {
        const previousCount = announcedCount;
        renderSelection();
        // The details panel describes a selection of two or more.
        if (previousCount >= 2 || selection.size >= 2) {
            renderDetails();
        }
    }

    // Forgets the selection; the caller renders.
    function resetSelection() {
        selection.clear();
        rangeAnchor = null;
        rangeEnd = null;
    }

    function clearSelection() {
        resetSelection();
        selectionChanged();
    }

    function setAnchor(key) {
        rangeAnchor = key;
        rangeEnd = key;
        rangeBase = new Set(selection);
    }

    function toggleSelected(key, selected) {
        if (selected) {
            selection.add(key);
        } else {
            selection.delete(key);
        }

        setAnchor(key);
        selectionChanged();
    }

    // Selects from the anchor to the entry, in the displayed order.
    function selectRange(key) {
        const keys = shownKeys();
        if (!keys.includes(rangeAnchor)) {
            setAnchor(keys.includes(currentKey) ? currentKey : key);
        }

        const [first, last] = [keys.indexOf(rangeAnchor), keys.indexOf(key)].sort((a, b) => a - b);
        selection.clear();
        [...rangeBase, ...keys.slice(first, last + 1)].forEach((path) => selection.add(path));
        rangeEnd = key;
        selectionChanged();
    }

    function selectEverything() {
        shownKeys().forEach((key) => selection.add(key));
        selectionChanged();
    }

    // Gives the focus back to the listing when the control that had it is gone.
    function focusListing() {
        const active = document.activeElement;
        if (trashMode || (active !== document.body && view.contains(active) && active.offsetParent !== null)) {
            return;
        }

        const items = Array.from(entryList().children);
        const item = items.find((candidate) => candidate.dataset.key === currentKey) ?? items[0];
        (item ? primaryControl(item) : breadcrumb.querySelector('[aria-current]'))?.focus();
    }

    // Group actions

    function isBusy() {
        if (groupBusy) {
            showNotice(t('operation.busy'));
        }

        return groupBusy;
    }

    // Sends one request per entry, asking once about the names that are taken.
    // operation, when given, shows the progress of long requests and stops the group.
    async function runBatch(entries, { progress, failed, send, operation }) {
        const conflicts = [];
        const failures = [];
        async function attempt(items, keepBoth) {
            for (const [index, entry] of items.entries()) {
                if (operation?.cancelled) {
                    break;
                }

                showNotice(progress(index + 1, items.length));
                try {
                    await (operation
                        ? operation.run((operationId) => send(entry, keepBoth, operationId), index)
                        : send(entry, keepBoth));
                } catch (error) {
                    const problem = await toProblem(error);
                    if (problem.code === 'Cancelled' && operation) {
                        operation.cancelled = true;
                    } else if (!keepBoth && problem.code === 'AlreadyExists') {
                        conflicts.push(entry);
                    } else {
                        failures.push({ name: entry.Name, reason: problem.message });
                    }
                }
            }
        }

        groupBusy = true;
        showError('');
        try {
            await attempt(entries, false);
            showNotice('');
            const message = tn('conflict.many', conflicts.length);
            if (conflicts.length > 0 && !operation?.cancelled && await askKeepBoth(view, message, t('conflict.skip'))) {
                await attempt(conflicts, true);
                showNotice('');
            }
        } finally {
            groupBusy = false;
            operation?.close();
        }

        if (failures.length > 0) {
            let names = failures.slice(0, MAX_REPORTED_NAMES).map((failure) => failure.name).join(', ');
            const more = failures.length - MAX_REPORTED_NAMES;
            if (more > 0) {
                names = tn('batch.andMore', more, { names });
            }

            showError(`${failed(tn('items', failures.length), names)}\n${failures[0].reason}`);
        }
    }

    // One refresh after the whole group.
    async function finishGroup() {
        resetSelection();
        selectionChanged();
        await refresh();
        focusListing();
    }

    async function transferEntries(entries, rootId, destination, move) {
        // Moving an entry into its own folder would do nothing.
        const items = move && destination.rootId === rootId
            ? entries.filter((entry) => parentPath(entry.Path) !== destination.path)
            : entries;
        let skippedLinks = 0;
        const operation = createOperation(
            move ? tn('operation.movingItems', items.length) : tn('operation.copyingItems', items.length),
            items.length);
        await runBatch(items, {
            operation,
            progress: (index, total) => (move
                ? t('batch.moving', { index, total })
                : t('batch.copying', { index, total })),
            failed: (count, names) => (move
                ? t('batch.moveFailed', { items: count, names })
                : t('batch.copyFailed', { items: count, names })),
            send: async (entry, keepBoth, operationId) => {
                const result = await postJson(`FileManager/Items/${move ? 'Move' : 'Copy'}`, {
                    RootId: rootId,
                    Path: entry.Path,
                    DestinationRootId: destination.rootId,
                    DestinationPath: destination.path,
                    KeepBoth: keepBoth
                }, { operationId });
                skippedLinks += result.SkippedLinks;
            }
        });
        if (skippedLinks > 0) {
            showNotice(tn('linksSkipped', skippedLinks));
        }

        if (operation.cancelled) {
            showNotice(t('operation.cancelled'));
        }

        await finishGroup();
    }

    async function transferSelection(move) {
        if (isBusy()) {
            return;
        }

        const entries = outermostEntries(selectedEntries());
        const { RootId, Path } = listing;
        const folders = new Set(entries.map((entry) => parentPath(entry.Path)));
        const commonPath = folders.size === 1 ? [...folders][0] : null;
        const destination = await pickDestination(view, {
            roots,
            rootId: RootId,
            startPath: commonPath ?? Path,
            unchangedPath: move ? commonPath : null,
            title: move ? tn('action.moveItems', entries.length) : tn('action.copyItems', entries.length),
            confirmLabel: move ? t('move.here') : t('copy.here'),
            check: (candidate) => (candidate.rootId === RootId && isWithinFolders(candidate.path, entries)
                ? t('picker.intoItself')
                : '')
        });
        if (destination) {
            await transferEntries(entries, RootId, destination, move);
        }
    }

    async function deleteSelection() {
        if (isBusy()) {
            return;
        }

        const entries = outermostEntries(selectedEntries());
        const rootId = listing.RootId;
        const choice = await confirmDelete(view, tn('delete.questionItems', entries.length));
        if (!choice) {
            return;
        }

        await runBatch(entries, {
            progress: (index, total) => t('batch.deleting', { index, total }),
            failed: (count, names) => t('batch.deleteFailed', { items: count, names }),
            send: (entry) => sendDelete('FileManager/Items', { rootId, path: entry.Path, permanent: choice.permanent })
        });
        await finishGroup();
    }

    // button is the "more" button of the entry: it gets the focus back when the menu closes.
    function openMenu(entry, rootId, button, anchor) {
        closeMenu?.(false);
        const group = selection.size >= 2 && selection.has(entry.Path);
        const menu = createElement('div', 'fmMenu');
        menu.setAttribute('role', 'menu');
        menu.setAttribute('aria-label', group
            ? tn('actions.forSelection', selection.size)
            : t('actions.for', { name: entry.Name }));

        const onOutside = (event) => {
            if (!menu.contains(event.target) && !button.contains(event.target)) {
                close(false);
            }
        };
        // A fixed menu does not follow its entry when the page moves.
        const onScroll = (event) => {
            if (!menu.contains(event.target)) {
                close();
            }
        };
        const onResize = () => close();

        function close(returnFocus = menu.contains(document.activeElement)) {
            document.removeEventListener('pointerdown', onOutside, true);
            document.removeEventListener('scroll', onScroll, true);
            window.removeEventListener('resize', onResize);
            menu.remove();
            button.setAttribute('aria-expanded', 'false');
            closeMenu = null;
            if (returnFocus) {
                button.focus({ preventScroll: true });
            }
        }

        const kind = fileKind(entry);
        const openAction = kind
            ? [[kind === 'text' ? t('common.edit') : t('common.preview'), () => openFile(entry, rootId, button)]]
            : [];
        const archiveActions = [];
        if (entry.IsDirectory) {
            archiveActions.push([t('common.downloadZip'), () => downloadZip(rootId, entry, button)]);
        } else if (entry.Name.toLowerCase().endsWith('.zip')) {
            archiveActions.push([t('common.extract'), () => extractEntry(entry, rootId, button)]);
        }

        const locationAction = results
            ? [[t('action.openLocation'), () => openFolder(rootId, parentPath(entry.Path), { focusKey: entry.Path })]]
            : [];
        const entryActions = [
            ...openAction,
            ...locationAction,
            [t('common.rename'), () => renameEntry(entry, rootId, button)],
            [t('common.move'), () => transferEntry(entry, rootId, button, true)],
            [t('common.copy'), () => transferEntry(entry, rootId, button, false)],
            ...archiveActions,
            [t('common.delete'), () => deleteEntry(entry, rootId, button)]
        ];
        const groupActions = [
            [tn('action.downloadItems', selection.size), () => downloadSelection(button)],
            [tn('action.moveItems', selection.size), () => transferSelection(true)],
            [tn('action.copyItems', selection.size), () => transferSelection(false)],
            [tn('action.deleteItems', selection.size), deleteSelection]
        ];
        const items = (group ? groupActions : entryActions).map(([text, action]) => {
            const item = createPlainButton(text, () => {
                close(true);
                action();
            });
            item.setAttribute('role', 'menuitem');
            item.tabIndex = -1;
            return item;
        });

        menu.addEventListener('keydown', (event) => {
            const index = items.indexOf(document.activeElement);
            const moves = {
                ArrowDown: (index + 1) % items.length,
                ArrowUp: (index + items.length - 1) % items.length,
                Home: 0,
                End: items.length - 1
            };

            if (event.key in moves) {
                event.preventDefault();
                event.stopPropagation();
                items[moves[event.key]].focus();
            } else if (event.key === 'Escape') {
                event.preventDefault();
                event.stopPropagation();
                close(true);
            } else if (event.key === 'Tab') {
                // Focus moves on from the button that opened the menu.
                close(true);
            }
        });

        menu.append(...items);
        // Outside the page: jellyfin-web may contain or transform it, which would offset and clip the menu.
        document.body.append(menu);
        placeMenu(menu, anchor);
        button.setAttribute('aria-expanded', 'true');
        document.addEventListener('pointerdown', onOutside, true);
        document.addEventListener('scroll', onScroll, true);
        window.addEventListener('resize', onResize);
        closeMenu = close;
        items[0].focus();
    }

    function createMoreButton(entry, rootId) {
        const button = createIconButton('more_vert', t('actions.more'), t('actions.for', { name: entry.Name }));
        button.classList.add('fmRowFocus');
        button.setAttribute('aria-haspopup', 'menu');
        button.setAttribute('aria-expanded', 'false');
        button.addEventListener('click', () => {
            if (button.getAttribute('aria-expanded') === 'true') {
                closeMenu(true);
            } else {
                openMenu(entry, rootId, button, elementAnchor(button));
            }
        });

        return button;
    }

    function addContextMenu(element, entry, rootId, button) {
        element.addEventListener('contextmenu', (event) => {
            event.preventDefault();
            // Some browsers report no position when the menu is asked for with the keyboard.
            const anchor = event.clientX || event.clientY
                ? pointAnchor(event.clientX, event.clientY)
                : elementAnchor(element);
            openMenu(entry, rootId, button, anchor);
        });
    }

    function createFileActions(entry, rootId, moreButton) {
        const actions = createElement('div', 'fmActions');
        if (!entry.IsDirectory) {
            const button = createIconButton('file_download', t('common.download'), t('actions.download', { name: entry.Name }));
            button.addEventListener('click', () => download(rootId, entry, button));
            actions.append(button);
        }

        actions.append(moreButton);
        return actions;
    }

    function createNameContent(entry) {
        const container = createElement('div', 'fmNameCell');
        container.append(entryIcon(entry));

        let name;
        if (entry.IsDirectory) {
            name = createPlainButton(entry.Name, () => openFolder(listing.RootId, entry.Path));
        } else if (fileKind(entry)) {
            const rootId = listing.RootId;
            name = createPlainButton(entry.Name, () => openFile(entry, rootId, name));
        } else {
            name = createElement('span', '', entry.Name);
        }

        name.classList.add('fmName');
        container.append(name);

        if (entry.IsLink) {
            container.append(...createLinkMark());
        }

        return container;
    }

    function createLinkMark() {
        const linkIcon = createIcon('link', 'fmLinkIcon');
        linkIcon.title = t('link.title');
        return [linkIcon, createElement('span', 'fmHidden', t('link.hidden'))];
    }

    function createSelectBox(entry) {
        const box = createElement('input', 'fmSelect');
        box.type = 'checkbox';
        box.setAttribute('aria-label', t('actions.select', { name: entry.Name }));
        return box;
    }

    function createRow(entry) {
        const row = createElement('tr');
        row.dataset.key = entry.Path;
        row.draggable = canDrag;
        const modified = formatDate(entry.Modified);
        row.append(createCell(createSelectBox(entry), 'fmSelectCell'), createCell(createNameContent(entry)));
        if (results) {
            row.append(createCell(parentPath(entry.Path) || '/', 'fmLocationCell'));
        }

        const moreButton = createMoreButton(entry, listing.RootId);
        row.append(
            createCell(entry.IsDirectory ? '' : formatSize(entry.Size), 'fmSizeCell'),
            createCell(modified, 'fmModified'),
            createCell(createFileActions(entry, listing.RootId, moreButton)));
        addContextMenu(row, entry, listing.RootId, moreButton);
        return row;
    }

    function stopThumbnails() {
        thumbnailGeneration++;
        thumbnailObserver?.disconnect();
        thumbnailObserver = null;
        thumbnailQueue.length = 0;
    }

    function observeThumbnails() {
        thumbnailObserver = new IntersectionObserver((records, observer) => {
            records.filter((record) => record.isIntersecting).forEach((record) => {
                observer.unobserve(record.target);
                thumbnailQueue.push(record.target);
            });
            loadQueuedThumbnails();
        }, { rootMargin: '200px' });
    }

    function loadQueuedThumbnails() {
        while (thumbnailQueue.length > 0 && thumbnailRequests < MAX_THUMBNAIL_REQUESTS) {
            showThumbnail(thumbnailQueue.shift());
        }
    }

    function discardThumbnail(key) {
        const cached = thumbnailCache.get(key);
        if (cached?.url) {
            URL.revokeObjectURL(cached.url);
        }

        thumbnailCache.delete(key);
    }

    function releaseThumbnails() {
        stopThumbnails();
        [...thumbnailCache.keys()].forEach(discardThumbnail);
    }

    // Drops the thumbnails used the longest ago; pending ones are not counted out.
    function trimThumbnails() {
        for (const [key, cached] of thumbnailCache) {
            if (thumbnailCache.size <= MAX_CACHED_THUMBNAILS) {
                break;
            }

            if (cached.url) {
                discardThumbnail(key);
            }
        }
    }

    function fetchThumbnailUrl(key, rootId, path, size) {
        let cached = thumbnailCache.get(key);
        if (cached) {
            // Moves it to the end of the eviction order.
            thumbnailCache.delete(key);
            thumbnailCache.set(key, cached);
            return cached.promise;
        }

        cached = { url: null, promise: null };
        thumbnailCache.set(key, cached);
        thumbnailRequests++;
        cached.promise = requestThumbnail(rootId, path, size)
            .then((blob) => {
                // The cache was released while the image was on its way.
                if (thumbnailCache.get(key) !== cached) {
                    throw new Error('The thumbnail is no longer needed.');
                }

                cached.url = URL.createObjectURL(blob);
                trimThumbnails();
                return cached.url;
            })
            .catch((error) => {
                if (thumbnailCache.get(key) === cached) {
                    thumbnailCache.delete(key);
                }

                throw error;
            })
            .finally(() => {
                thumbnailRequests--;
                loadQueuedThumbnails();
            });
        return cached.promise;
    }

    // The icon stays in place until the image has loaded, and for good when it cannot be.
    async function showThumbnail(box) {
        const { rootId, source, size } = thumbnailSources.get(box);
        const key = JSON.stringify([rootId, source.Path, source.Modified, source.Size, size]);
        const generation = thumbnailGeneration;
        let url;
        try {
            url = await fetchThumbnailUrl(key, rootId, source.Path, size);
        } catch (error) {
            if (!thumbnailFailureLogged) {
                thumbnailFailureLogged = true;
                console.debug('A thumbnail is not available.', error);
            }

            return;
        }

        if (generation !== thumbnailGeneration) {
            return;
        }

        const image = createElement('img');
        image.alt = '';
        image.decoding = 'async';
        image.draggable = false;
        image.addEventListener('load', () => box.classList.add('fmThumbLoaded'));
        image.addEventListener('error', () => {
            discardThumbnail(key);
            image.remove();
        });
        image.src = url;
        box.append(image);
    }

    // The files a video can take its thumbnail from, unknown in search results.
    function folderFiles(entries) {
        return results ? null : new Map(entries
            .filter((entry) => !entry.IsDirectory)
            .map((entry) => [entry.Name.toLowerCase(), entry]));
    }

    // files is null where the other files of the folder are unknown, as in search results.
    function createThumbnail(entry, rootId, files, size) {
        const box = createElement('span', 'fmThumb');
        box.append(entryIcon(entry, 'fmTileIcon'));
        const kind = fileKind(entry);
        let source = kind === 'image' ? entry : null;
        if (kind === 'video') {
            box.append(createIcon('play_arrow', 'fmVideoBadge'));
            source = files && findSidecar(entry, files);
        }

        if (source) {
            thumbnailSources.set(box, { rootId, source, size });
            thumbnailObserver?.observe(box);
        }

        return box;
    }

    function createTile(entry, files) {
        const rootId = listing.RootId;
        const tile = createElement('li', 'fmTile');
        tile.dataset.key = entry.Path;
        tile.draggable = canDrag;

        const main = createPlainButton('', () => {
            if (entry.IsDirectory) {
                openFolder(rootId, entry.Path);
            } else if (fileKind(entry)) {
                openFile(entry, rootId, main);
            } else {
                download(rootId, entry, main);
            }
        });
        main.classList.add('fmTileMain');
        main.title = entry.Name;
        const density = window.devicePixelRatio >= 2 ? 2 : 1;
        const size = Math.min(TILE_THUMBNAIL_SIZES[tileSize] * density, LARGE_THUMBNAIL_SIZE);
        main.append(createThumbnail(entry, rootId, files, size), createElement('span', 'fmTileName', entry.Name));
        if (results) {
            main.append(createElement('span', 'fmTileLocation', parentPath(entry.Path) || '/'));
        }

        if (entry.IsLink) {
            main.append(...createLinkMark());
        }

        const moreButton = createMoreButton(entry, rootId);
        tile.append(createSelectBox(entry), main, moreButton);
        addContextMenu(tile, entry, rootId, moreButton);
        return tile;
    }

    function createTrashRow(item, rootId) {
        const row = createElement('tr');
        row.dataset.key = item.Id;

        const name = createElement('div', 'fmNameCell');
        name.append(
            entryIcon(item),
            createElement('span', 'fmName', item.Name));

        const restoreButton = createIconButton('restore_from_trash', t('common.restore'), t('actions.restore', { name: item.Name }));
        restoreButton.classList.add('fmRowFocus');
        restoreButton.addEventListener('click', () => restore(item, rootId, restoreButton));
        const deleteButton = createIconButton('delete_forever', t('delete.permanently'), t('actions.deletePermanently', { name: item.Name }));
        deleteButton.addEventListener('click', () => deleteTrashItem(item, rootId, deleteButton));
        const actions = createElement('div', 'fmActions');
        actions.append(restoreButton, deleteButton);

        row.append(
            createCell(name),
            createCell(createElement('span', 'fmName', item.OriginalPath)),
            createCell(item.IsDirectory ? '' : formatSize(item.Size), 'fmNarrowHidden'),
            createCell(formatDate(item.Deleted), 'fmNarrowHidden'),
            createCell(actions));
        return row;
    }

    function renderRows() {
        closeMenu?.();
        // The dragged entries belong to the listing that is being replaced.
        endDrag();
        table.classList.toggle('fmSearching', results !== null);
        locationHeader.hidden = !results;
        stopThumbnails();
        body.replaceChildren();
        grid.replaceChildren();
        const entries = sortEntries(shownEntries(), sort);
        observeThumbnails();
        if (viewMode === 'grid') {
            const files = folderFiles(entries);
            grid.append(...entries.map((entry) => createTile(entry, files)));
        } else {
            body.append(...entries.map(createRow));
        }

        showEntryList(entries.length > 0);
        markCurrent();
        const shown = new Set(entries.map((entry) => entry.Path));
        [...selection].filter((path) => !shown.has(path)).forEach((path) => selection.delete(path));
        renderSelection();
        renderDetails();
    }

    function markCurrent() {
        [...body.children, ...grid.children].forEach((item) => {
            if (item.dataset.key === currentKey) {
                item.setAttribute('aria-current', 'true');
            } else {
                item.removeAttribute('aria-current');
            }
        });
    }

    // Focusing or clicking a row or tile makes its entry the current one.
    function setCurrent(event) {
        const key = event.target.closest('[data-key]')?.dataset.key;
        if (key !== undefined && key !== currentKey) {
            currentKey = key;
            markCurrent();
            renderDetails();
        }
    }

    function createDetailsButton(action, text, onClick) {
        const button = createRaisedButton(text, false);
        button.dataset.action = action;
        button.addEventListener('click', () => onClick(button));
        return button;
    }

    function createEntryDetails(entry) {
        const rootId = listing.RootId;
        const facts = [[t('details.kind'), kindLabel(entry)]];
        if (entry.IsLink) {
            facts.push([t('details.note'), t('link.title')]);
        }

        if (!entry.IsDirectory && typeof entry.Size === 'number') {
            facts.push([t('common.size'), formatSize(entry.Size)]);
        }

        facts.push([t('common.modified'), formatDate(entry.Modified)]);
        if (entry.Mode) {
            facts.push([t('details.permissions'), entry.Mode]);
        }

        if (results) {
            facts.push([t('common.location'), parentPath(entry.Path) || '/']);
        }

        const list = createElement('dl', 'fmDetailsList');
        list.append(...facts.flatMap(([term, value]) => [createElement('dt', '', term), createElement('dd', '', value)]));

        const buttons = [];
        const kind = fileKind(entry);
        if (entry.IsDirectory) {
            buttons.push(
                createDetailsButton('open', t('common.open'), () => openFolder(rootId, entry.Path)),
                createDetailsButton('download', t('common.downloadZip'), (button) => downloadZip(rootId, entry, button)));
        } else {
            if (kind) {
                buttons.push(createDetailsButton(
                    'open', kind === 'text' ? t('common.edit') : t('common.preview'),
                    (button) => openFile(entry, rootId, button)));
            }

            buttons.push(createDetailsButton('download', t('common.download'), (button) => download(rootId, entry, button)));
        }

        buttons.push(
            createDetailsButton('rename', t('common.rename'), (button) => renameEntry(entry, rootId, button)),
            createDetailsButton('delete', t('common.delete'), (button) => deleteEntry(entry, rootId, button)));
        const actions = createElement('div', 'fmDetailsActions');
        actions.append(...buttons);

        return [
            createThumbnail(entry, rootId, folderFiles(shownEntries()), LARGE_THUMBNAIL_SIZE),
            createElement('h3', 'fmDetailsName', entry.Name),
            list,
            actions
        ];
    }

    function createFolderDetails() {
        const root = roots.find((candidate) => candidate.Id === listing.RootId);
        const name = listing.Path ? listing.Path.split('/').pop() : root?.Name ?? t('common.folder');
        const box = createElement('span', 'fmThumb');
        box.append(entryIcon({ Name: name, IsDirectory: true }, 'fmTileIcon'));
        return [
            box,
            createElement('h3', 'fmDetailsName', name),
            createElement('p', '', tn('items', listing.Entries.length)),
            createElement('p', 'fmDetailsSpace', spaceText.textContent)
        ];
    }

    function createSelectionDetails() {
        const size = filesSize(selectedEntries());
        const actions = createElement('div', 'fmDetailsActions');
        actions.append(
            createDetailsButton('download', t('common.downloadZip'), downloadSelection),
            createDetailsButton('move', t('common.move'), () => transferSelection(true)),
            createDetailsButton('copy', t('common.copy'), () => transferSelection(false)),
            createDetailsButton('delete', t('common.delete'), deleteSelection));
        return [
            createElement('h3', 'fmDetailsName', tn('details.selected', selection.size)),
            ...(size ? [createElement('p', '', size)] : []),
            actions
        ];
    }

    // Describes the selection of several entries, else the current entry,
    // or the listed folder when there is none.
    function renderDetails() {
        const focused = details.contains(document.activeElement) ? document.activeElement.dataset.action : undefined;
        details.querySelectorAll('.fmThumb').forEach((box) => thumbnailObserver?.unobserve(box));
        details.hidden = !detailsShown || trashMode || !listing;
        if (details.hidden) {
            detailsKey = '';
            details.replaceChildren();
            return;
        }

        const entry = shownEntries().find((candidate) => candidate.Path === currentKey);
        const described = JSON.stringify(selection.size >= 2
            ? ['selection']
            : [listing.RootId, entry?.Path ?? null, listing.Path]);
        details.classList.toggle('fmFresh', described !== detailsKey);
        detailsKey = described;
        if (selection.size >= 2) {
            details.replaceChildren(...createSelectionDetails());
        } else {
            details.replaceChildren(...(entry ? createEntryDetails(entry) : createFolderDetails()));
        }

        if (focused) {
            details.querySelector(`[data-action="${focused}"]`)?.focus();
        }
    }

    function showSpace(text) {
        spaceText.textContent = text;
        const line = details.querySelector('.fmDetailsSpace');
        if (line) {
            line.textContent = text;
        }
    }

    // Called after every load, so changes to the content are reflected too.
    async function updateSpace() {
        const id = ++spaceRequestId;
        const { rootId, path } = target;
        const key = JSON.stringify([rootId, path]);
        if (key !== spaceKey) {
            spaceKey = key;
            showSpace('');
        }

        let text = '';
        try {
            const space = await getJson('FileManager/Space', path ? { rootId, path } : { rootId });
            text = t('status.space', { free: formatSize(space.FreeBytes), total: formatSize(space.TotalBytes) });
        } catch {
            // The free space is informative only: browsing works without it.
        }

        if (id === spaceRequestId) {
            showSpace(text);
        }
    }

    function renderSortState() {
        sortHeaders.forEach((header) => {
            if (header.dataset.sort === sort.key) {
                header.setAttribute('aria-sort', sort.ascending ? 'ascending' : 'descending');
            } else {
                header.removeAttribute('aria-sort');
            }
        });
        sortSelect.value = sort.key;
        const label = sort.ascending ? t('sort.ascending') : t('sort.descending');
        sortDirection.title = label;
        sortDirection.setAttribute('aria-label', label);
        const icon = sortDirection.querySelector('.material-icons');
        icon.classList.toggle('arrow_upward', sort.ascending);
        icon.classList.toggle('arrow_downward', !sort.ascending);
    }

    function sortBy(key, ascending) {
        sort.key = key;
        sort.ascending = ascending;
        renderSortState();
        if (listing) {
            renderRows();
        }
    }

    function renderBreadcrumb() {
        const root = roots.find((candidate) => candidate.Id === listing.RootId);
        const segments = listing.Path ? listing.Path.split('/') : [];
        const names = [root ? root.Name : t('common.folder'), ...segments];
        const nodes = names.flatMap((name, index) => {
            const path = segments.slice(0, index).join('/');
            const crumb = createPlainButton(name, () => openFolder(listing.RootId, path));
            crumb.dataset.path = path;
            if (index === names.length - 1) {
                crumb.setAttribute('aria-current', 'location');
            }

            if (index === 0) {
                return [crumb];
            }

            const separator = createElement('span', 'fmCrumbSeparator', '/');
            separator.setAttribute('aria-hidden', 'true');
            return [separator, crumb];
        });
        breadcrumb.replaceChildren(...nodes);
    }

    // Rendering replaces or disables controls; keyboard users must not lose their place.
    // Within the same place the focus returns to the entry it was on, or to the one named by focusKey.
    function renderKeepingFocus(rows, render, { samePlace = true, focusKey } = {}) {
        // An open menu is outside the page: closing it first puts the focus back on its entry.
        closeMenu?.();
        const previous = view.contains(document.activeElement) ? document.activeElement : null;
        const previousRow = previous?.closest('[data-key]');
        const key = focusKey ?? previousRow?.dataset.key;
        const index = previousRow ? Array.from(previousRow.parentElement.children).indexOf(previousRow) : 0;
        render();

        // The details panel puts the focus back on its own buttons.
        if (!previous || details.contains(document.activeElement) || (previous.isConnected && !previous.disabled && previous.offsetParent !== null)) {
            return;
        }

        let control = rows.querySelector('button');
        if (samePlace) {
            const row = Array.from(rows.children).find((candidate) => candidate.dataset.key === key)
                || rows.children[Math.min(index, rows.children.length - 1)];
            control = row?.querySelector('.fmRowFocus');
        }

        (control || (trashMode ? trashButton : breadcrumb.querySelector('[aria-current]')))?.focus();
    }

    function showListing(result, focusKey) {
        const samePlace = focusKey !== undefined
            || (listing?.RootId === result.RootId && listing?.Path === result.Path);
        renderKeepingFocus(entryList(), () => {
            if (focusKey !== undefined) {
                currentKey = focusKey;
            } else if (!samePlace) {
                currentKey = null;
            }

            if (results || listing?.RootId !== result.RootId || listing?.Path !== result.Path) {
                resetSelection();
            }

            listing = result;
            target = { rootId: result.RootId, path: result.Path };
            if (results) {
                results = null;
                searchInput.value = '';
            }

            rootSelect.value = result.RootId;
            updateToolbar();
            renderBreadcrumb();
            renderSearchState();
            renderRows();
            setLoading(false);
        }, { samePlace, focusKey });
        saveLocation(target);
        updateSpace();
    }

    async function openFolder(rootId, path, { keepMessages = false, focusKey } = {}) {
        target = { rootId, path };
        searchRequest = null;
        const id = beginRequest(keepMessages);
        try {
            const result = await fetchListing(rootId, path);
            if (id === requestId) {
                showListing(result, focusKey);
            }
        } catch (error) {
            await fail(error, id);
        }
    }

    function renderSearchState() {
        searchHeader.hidden = !results;
        if (!results) {
            return;
        }

        searchTitle.textContent = t('search.title', {
            query: results.Query,
            location: locationLabel(roots, results.RootId, results.Path)
        });
        searchNote.textContent = results.Truncated ? tn('search.truncated', results.Entries.length) : '';
    }

    async function runSearch(request, { keepMessages = false, focusKey } = {}) {
        searchRequest = request;
        const id = beginRequest(keepMessages);
        try {
            const result = await getJson('FileManager/Search', request);
            if (id !== requestId) {
                return;
            }

            renderKeepingFocus(entryList(), () => {
                if (results?.RootId !== result.RootId || results?.Path !== result.Path || results?.Query !== result.Query) {
                    resetSelection();
                }

                results = result;
                currentKey = focusKey ?? currentKey;
                updateToolbar();
                renderSearchState();
                renderRows();
                setLoading(false);
            }, { focusKey });
            updateSpace();
        } catch (error) {
            await fail(error, id);
        }
    }

    // Drops the results and puts the listed folder back on the page.
    function leaveSearch() {
        searchRequest = null;
        searchInput.value = '';
        if (!results) {
            return;
        }

        results = null;
        resetSelection();
        renderSearchState();
        if (listing) {
            renderRows();
            renderCount();
        }

        renderEmpty();
    }

    function closeSearch() {
        searchInput.value = '';
        searchInput.focus();
        openFolder(listing.RootId, listing.Path);
    }

    async function retentionNote() {
        try {
            const { TrashRetentionDays: days } = await ApiClient.getPluginConfiguration(PLUGIN_ID);
            if (!Number.isInteger(days)) {
                return '';
            }

            return days === 0 ? t('trash.kept') : tn('trash.retention', days);
        } catch {
            // The note is informative only: the trash works without it.
            return '';
        }
    }

    async function loadTrash({ keepMessages = false } = {}) {
        const { rootId } = target;
        const id = beginRequest(keepMessages);
        try {
            const [items, note] = await Promise.all([getJson('FileManager/Trash', { rootId }), retentionNote()]);
            if (id !== requestId) {
                return;
            }

            renderKeepingFocus(trashBody, () => {
                trashItems = items;
                rootSelect.value = rootId;
                updateToolbar();
                trashNote.textContent = note;
                trashNote.hidden = !note;
                trashBody.replaceChildren(...items.map((item) => createTrashRow(item, rootId)));
                trashTable.hidden = items.length === 0;
                setLoading(false);
            });
            updateSpace();
        } catch (error) {
            await fail(error, id);
        }
    }

    function refresh(focusKey) {
        if (!target) {
            return Promise.resolve();
        }

        if (trashMode) {
            return loadTrash({ keepMessages: true });
        }

        return searchRequest
            ? runSearch(searchRequest, { keepMessages: true, focusKey })
            : openFolder(target.rootId, target.path, { keepMessages: true, focusKey });
    }

    function clearTrash() {
        trashItems = null;
        trashBody.replaceChildren();
        trashTable.hidden = true;
        trashNote.hidden = true;
    }

    // Hides what belongs to the other view; loading the new one shows its content.
    function setTrashMode(enabled) {
        closeMenu?.();
        trashMode = enabled;
        resetSelection();
        renderSelection();
        leaveSearch();
        stopThumbnails();
        showEntryList(false);
        clearTrash();
        updateToolbar();
        renderDetails();
        renderEmpty();
    }

    function renderRootOptions() {
        rootSelect.replaceChildren(...roots.map((root) => {
            const option = createElement('option', '', root.Available ? root.Name : t('root.unavailable', { name: root.Name }));
            option.value = root.Id;
            option.disabled = !root.Available;
            return option;
        }));
    }

    function clearListing() {
        listing = null;
        endDrag();
        leaveSearch();
        closeMenu?.();
        breadcrumb.replaceChildren();
        stopThumbnails();
        body.replaceChildren();
        grid.replaceChildren();
        showEntryList(false);
        resetSelection();
        renderSelection();
        renderDetails();
        spaceRequestId++;
        spaceKey = null;
        showSpace('');
        renderEmpty();
    }

    function isAvailable(rootId) {
        return roots.some((root) => root.Id === rootId && root.Available);
    }

    function showNoRoots() {
        clearListing();
        target = null;
        setTrashMode(false);
        noRootsShown = true;
        setLoading(false);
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

    // Reloads the roots and returns to the last visited folder, or to the open trash.
    async function reload() {
        searchRequest = null;
        noRootsShown = false;
        const id = beginRequest();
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

            if (listing && !isAvailable(listing.RootId)) {
                clearListing();
            }

            if (target && !isAvailable(target.rootId)) {
                target = null;
                setTrashMode(false);
            }

            if (trashMode) {
                await loadTrash();
                return;
            }

            const initial = await fetchInitialListing();
            if (id === requestId) {
                showListing(initial);
            }
        } catch (error) {
            await fail(error, id);
        }
    }

    // Pointer selection

    // Runs before the listeners of the controls, so a modified click activates nothing.
    function selectByClick(event) {
        const item = event.target.closest('[data-key]');
        if (!item) {
            return;
        }

        const key = item.dataset.key;
        if (event.target.matches('.fmSelect')) {
            if (event.shiftKey) {
                selectRange(key);
            } else {
                toggleSelected(key, event.target.checked);
            }

            return;
        }

        const button = event.target.closest('button');
        // A tile is its main button, so that one does not count as a button of the tile.
        if (!(event.ctrlKey || event.metaKey || event.shiftKey) || (button && !button.classList.contains('fmTileMain'))) {
            return;
        }

        event.preventDefault();
        event.stopPropagation();
        if (event.shiftKey) {
            selectRange(key);
        } else {
            toggleSelected(key, !selection.has(key));
        }

        setCurrent(event);
        // The shortcuts need the focus in the listing.
        if (!item.contains(document.activeElement)) {
            primaryControl(item).focus({ preventScroll: true });
        }
    }

    // Keyboard shortcuts

    function neighbourIndex(key, items, index) {
        const isGrid = viewMode === 'grid';
        const columns = isGrid ? items.filter((item) => item.offsetTop === items[0].offsetTop).length : 1;
        const last = items.length - 1;
        const lastRowStart = last - (last % columns);
        const targets = {
            ArrowUp: index >= columns ? index - columns : index,
            ArrowDown: index < lastRowStart ? Math.min(index + columns, last) : index,
            Home: 0,
            End: last
        };
        if (isGrid) {
            targets.ArrowLeft = Math.max(index - 1, 0);
            targets.ArrowRight = Math.min(index + 1, last);
        }

        return targets[key] ?? null;
    }

    function moveFocus(event, item) {
        const items = Array.from(item.parentElement.children);
        const index = neighbourIndex(event.key, items, items.indexOf(item));
        if (index === null) {
            return false;
        }

        const next = items[index];
        if (event.shiftKey) {
            // A range starts over when the focus has left the end of the last one.
            if (rangeEnd !== item.dataset.key) {
                setAnchor(item.dataset.key);
            }

            selectRange(next.dataset.key);
        }

        (event.target.matches('.fmSelect') ? next.querySelector('.fmSelect') : primaryControl(next)).focus();
        return true;
    }

    function deleteByKey(entry, control) {
        if (selection.size >= 2) {
            deleteSelection();
        } else {
            const selected = selectedEntries()[0] ?? entry;
            deleteEntry(selected, listing.RootId, control);
        }
    }

    function runShortcut(event) {
        const item = event.target.closest('[data-key]');
        if (!item || closeMenu) {
            return;
        }

        const key = item.dataset.key;
        const entry = shownEntries().find((candidate) => candidate.Path === key);
        const command = event.ctrlKey || event.metaKey;
        const modified = command || event.altKey || event.shiftKey;
        if (command && !event.altKey && !event.shiftKey && event.key.toLowerCase() === 'a') {
            selectEverything();
        } else if (command && !event.altKey && event.key === ' ') {
            spaceToggled = true;
            toggleSelected(key, !selection.has(key));
        } else if (command || event.altKey) {
            return;
        } else if (!modified && event.key === 'Escape' && selection.size > 0) {
            clearSelection();
        } else if (!modified && event.key === 'Delete') {
            deleteByKey(entry, primaryControl(item));
        } else if (!modified && event.key === 'F2') {
            renameEntry(entry, listing.RootId, primaryControl(item));
        } else if (!moveFocus(event, item)) {
            return;
        }

        event.preventDefault();
        // Keeps the shortcuts of jellyfin-web from acting on the same key.
        event.stopPropagation();
    }

    // Drag and drop

    function startDrag(event) {
        const item = event.target.closest?.('[data-key]');
        if (!item) {
            return;
        }

        const key = item.dataset.key;
        const entries = selection.has(key)
            ? selectedEntries()
            : shownEntries().filter((entry) => entry.Path === key);
        dragState = { id: createId(), rootId: listing.RootId, entries: outermostEntries(entries) };
        event.dataTransfer.setData(DRAG_TYPE, dragState.id);
        // Both, or the browser would refuse a drop that copies.
        event.dataTransfer.effectAllowed = 'copyMove';
    }

    function highlight(element) {
        dropElement?.classList.remove('fmDropTarget', 'fmDropActive');
        dropElement = element ?? null;
        dropElement?.classList.add(dropElement === dropZone ? 'fmDropActive' : 'fmDropTarget');
    }

    function endDrag() {
        dragState = null;
        highlight(null);
    }

    // The folder row or tile under the pointer, unless it is a link.
    function folderUnder(node) {
        const item = node.closest('[data-key]');
        if (!item || !entryList().contains(item)) {
            return null;
        }

        const entry = shownEntries().find((candidate) => candidate.Path === item.dataset.key);
        return entry?.IsDirectory && !entry.IsLink ? { element: item, path: entry.Path } : null;
    }

    // Where dragged entries would go: a folder of the list, the breadcrumbs or the Up button.
    function entryDropTarget(node) {
        if (!dragState) {
            return null;
        }

        let target = folderUnder(node);
        const crumb = node.closest('.fmBreadcrumb button');
        if (crumb) {
            target = { element: crumb, path: crumb.dataset.path };
        } else if (!results && listing.Path && upButton.contains(node)) {
            target = { element: upButton, path: parentPath(listing.Path) };
        }

        // Not into a dragged folder, nor where every dragged entry already is.
        const { entries } = dragState;
        const useful = target && !isWithinFolders(target.path, entries)
            && entries.some((entry) => parentPath(entry.Path) !== target.path);
        return useful ? target : null;
    }

    function fileDropTarget(node) {
        if (results || !dropZone.contains(node)) {
            return null;
        }

        return folderUnder(node) ?? { element: dropZone, path: listing.Path };
    }

    // The drag that was dropped, only if this page started it and its entries are still listed.
    // Another tab drags with the same type, so the type alone does not tell.
    function takeDrag(dataTransfer) {
        const dragged = dragState;
        dragState = null;
        if (!dragged || dataTransfer.getData(DRAG_TYPE) !== dragged.id || dragged.rootId !== listing.RootId) {
            return null;
        }

        const shown = new Set(shownEntries());
        return dragged.entries.every((entry) => shown.has(entry)) ? dragged : null;
    }

    // internal tells dragged entries apart from files; null means the drag is neither.
    function inspectDrag(event) {
        const types = event.dataTransfer.types;
        const internal = types.includes(DRAG_TYPE);
        if (!internal && !types.includes('Files')) {
            return null;
        }

        const node = event.target instanceof Element ? event.target : event.target.parentElement;
        let target = null;
        if (!trashMode && listing) {
            target = internal ? entryDropTarget(node) : fileDropTarget(node);
        }

        return { internal, target };
    }

    function copiesOnDrop(event) {
        return isMac ? event.altKey : event.ctrlKey;
    }

    function dragOver(event) {
        const drag = inspectDrag(event);
        if (!drag) {
            return;
        }

        highlight(drag.target?.element);
        if (drag.target) {
            event.preventDefault();
            event.dataTransfer.dropEffect = !drag.internal || copiesOnDrop(event) ? 'copy' : 'move';
        } else if (!drag.internal) {
            // Refuses the files, which the browser would otherwise open in place of the page.
            event.preventDefault();
            event.dataTransfer.dropEffect = 'none';
        }
    }

    async function dropEntries({ rootId, entries }, path, copy) {
        if (isBusy()) {
            return;
        }

        const destination = { rootId: listing.RootId, path };
        if (entries.length > 1) {
            const location = locationLabel(roots, destination.rootId, path);
            const confirmed = await confirmAction(
                view,
                copy ? t('drop.copyTitle') : t('drop.moveTitle'),
                copy
                    ? tn('drop.copyQuestion', entries.length, { location })
                    : tn('drop.moveQuestion', entries.length, { location }),
                copy ? t('common.copy') : t('common.move'));
            if (!confirmed) {
                return;
            }
        }

        await transferEntries(entries, rootId, destination, !copy);
    }

    function dropFiles(dataTransfer, path) {
        // The dropped data can only be read while the event is being handled.
        const folders = [];
        const files = [];
        Array.from(dataTransfer.items)
            .filter((item) => item.kind === 'file')
            .forEach((item) => {
                const entry = item.webkitGetAsEntry?.();
                if (entry?.isDirectory) {
                    folders.push(entry);
                } else {
                    const file = item.getAsFile();
                    if (file) {
                        files.push(file);
                    }
                }
            });
        if (folders.length === 0) {
            uploadFiles(files, path);
        } else {
            runUpload(path, (upload) => readDroppedEntries(upload, folders, files));
        }
    }

    function drop(event) {
        const drag = inspectDrag(event);
        highlight(null);
        if (!drag) {
            return;
        }

        if (!drag.internal || drag.target) {
            event.preventDefault();
        }

        if (!drag.target) {
            return;
        }

        if (drag.internal) {
            const dragged = takeDrag(event.dataTransfer);
            if (dragged) {
                dropEntries(dragged, drag.target.path, copiesOnDrop(event));
            }
        } else {
            dropFiles(event.dataTransfer, drag.target.path);
        }
    }

    rootSelect.addEventListener('change', () => {
        if (trashMode) {
            target = { rootId: rootSelect.value, path: '' };
            clearTrash();
            loadTrash();
        } else {
            openFolder(rootSelect.value, '');
        }
    });
    upButton.addEventListener('click', () => openFolder(listing.RootId, parentPath(listing.Path)));
    refreshButton.addEventListener('click', () => {
        if (searchRequest) {
            runSearch(searchRequest);
        } else {
            reload();
        }
    });
    scanButton.addEventListener('click', scanLibraries);
    searchForm.addEventListener('submit', (event) => {
        event.preventDefault();
        const query = searchInput.value.trim();
        if (listing && query) {
            runSearch({ rootId: listing.RootId, path: listing.Path, query });
        }
    });
    searchInput.addEventListener('keydown', (event) => {
        if (event.key === 'Escape' && results) {
            event.preventDefault();
            event.stopPropagation();
            closeSearch();
        }
    });
    searchClear.addEventListener('click', closeSearch);
    const setViewMode = (mode) => {
        if (mode === viewMode) {
            return;
        }

        viewMode = mode;
        saveViewMode(viewMode);
        updateToolbar();
        if (listing) {
            renderRows();
        }
    };
    viewList.addEventListener('click', () => setViewMode('list'));
    viewGrid.addEventListener('click', () => setViewMode('grid'));
    tileSizeSelect.addEventListener('change', () => {
        tileSize = tileSizeSelect.value;
        saveTileSize(tileSize);
        updateToolbar();
        if (listing) {
            renderRows();
        }
    });
    detailsToggle.addEventListener('click', () => {
        detailsShown = !detailsShown;
        saveDetailsShown(detailsShown);
        updateToolbar();
        renderDetails();
    });
    sortSelect.addEventListener('change', () => sortBy(sortSelect.value, true));
    sortDirection.addEventListener('click', () => sortBy(sort.key, !sort.ascending));
    [body, grid].forEach((list) => {
        list.addEventListener('focusin', setCurrent);
        // Not every browser focuses what is clicked, and not all of a row takes the focus.
        list.addEventListener('click', setCurrent);
        list.addEventListener('contextmenu', setCurrent);
        list.addEventListener('click', selectByClick, true);
        // A range selection must not select the text in between.
        list.addEventListener('mousedown', (event) => {
            if (event.shiftKey) {
                event.preventDefault();
            }
        });
        list.addEventListener('keydown', runShortcut);
        list.addEventListener('keyup', (event) => {
            if (event.key === ' ' && spaceToggled) {
                spaceToggled = false;
                event.preventDefault();
            }
        });
        list.addEventListener('dragstart', startDrag);
        list.addEventListener('dragend', endDrag);
    });
    selectAll.addEventListener('change', () => {
        if (selectAll.checked) {
            selectEverything();
        } else {
            clearSelection();
        }
    });
    selectionZip.addEventListener('click', () => downloadSelection(selectionZip));
    view.querySelector('.fmSelectionMove').addEventListener('click', () => transferSelection(true));
    view.querySelector('.fmSelectionCopy').addEventListener('click', () => transferSelection(false));
    view.querySelector('.fmSelectionDelete').addEventListener('click', deleteSelection);
    view.querySelector('.fmSelectionClear').addEventListener('click', () => {
        clearSelection();
        focusListing();
    });
    newFolderButton.addEventListener('click', createFolder);
    uploadButton.addEventListener('click', () => fileInput.click());
    fileInput.addEventListener('change', () => {
        const files = Array.from(fileInput.files);
        // Allows choosing the same files again.
        fileInput.value = '';
        uploadFiles(files);
    });
    uploadFolderButton.addEventListener('click', () => folderInput.click());
    folderInput.addEventListener('change', () => {
        const files = Array.from(folderInput.files);
        folderInput.value = '';
        uploadPickedFolder(files);
    });
    uploadCancel.addEventListener('click', () => {
        if (activeUpload) {
            activeUpload.cancelled = true;
            activeUpload.request?.abort();
        }
    });
    trashButton.addEventListener('click', () => {
        if (trashMode) {
            setTrashMode(false);
            openFolder(target.rootId, target.path);
        } else {
            setTrashMode(true);
            loadTrash();
        }
    });
    emptyTrashButton.addEventListener('click', emptyTrash);

    view.addEventListener('dragenter', dragOver);
    view.addEventListener('dragover', dragOver);
    view.addEventListener('dragleave', (event) => {
        if (!view.contains(event.relatedTarget)) {
            highlight(null);
        }
    });
    view.addEventListener('drop', drop);

    sortHeaders.forEach((header) => {
        header.querySelector('button').addEventListener('click', () => {
            const key = header.dataset.sort;
            sortBy(key, sort.key === key ? !sort.ascending : true);
        });
    });

    view.addEventListener('viewshow', async () => {
        operations.forEach((operation) => operation.resume());
        await loadStrings();
        localizeDocument(view);
        updateToolbar();
        renderSortState();
        reload();
    });
    view.addEventListener('viewbeforehide', () => {
        closeMenu?.();
        endDrag();
        stopSkeletonTimer();
        releaseThumbnails();
        operations.forEach((operation) => operation.pause());
        view.querySelectorAll('dialog').forEach((dialog) => dialog.close());
    });
    view.addEventListener('viewdestroy', () => {
        stopSkeletonTimer();
        releaseThumbnails();
        operations.forEach((operation) => operation.pause());
    });
}
