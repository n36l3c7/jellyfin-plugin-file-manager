import { describeServerError, loadStrings, localizeDocument, t } from './configurationpage?name=filemanageri18n';

const PLUGIN_ID = 'a7c1d6f2-5b3e-4c8a-9e41-2f6d8b0c73a5';
const ABSOLUTE_PATH = /^(\/|[A-Za-z]:[\\/])/;
const DIGITS = /^\d+$/;
const MAX_INTEGER = 2147483647;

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

// Form used only to detect that two entries point to the same folder.
function comparablePath(path) {
    const isWindows = /^[A-Za-z]:/.test(path);
    const unified = isWindows ? path.replace(/\\/g, '/').toLowerCase() : path;
    return unified.replace(/(?!^)\/+$/, '');
}

// Form used only to compare where roots lie: one separator, none repeated or trailing.
function normalizedPath(path) {
    const unified = /^[A-Za-z]:/.test(path) ? path.replace(/\\/g, '/') : path;
    return unified.replace(/\/{2,}/g, '/').replace(/\/$/, '');
}

// Every pair of roots where one is the other or lies inside it.
function overlappingRoots(roots) {
    const pairs = [];
    roots.forEach((first, index) => {
        roots.slice(index + 1).forEach((second) => {
            const a = normalizedPath(first.Path);
            const b = normalizedPath(second.Path);
            if (a === b || a.startsWith(`${b}/`) || b.startsWith(`${a}/`)) {
                pairs.push([first, second]);
            }
        });
    });
    return pairs;
}

async function errorMessage(error) {
    if (error && typeof error.json === 'function') {
        try {
            const problem = await error.json();
            const text = describeServerError(problem.title, problem.detail) || problem.title;
            if (text) {
                return text;
            }
        } catch {
            // The body is not problem JSON: fall back to the status code.
        }

        return t('error.status', { status: error.status });
    }

    return (error && error.message) || t('error.unreachable');
}

function createTextField(label, value, className) {
    const container = document.createElement('div');
    container.className = `inputContainer ${className}`;
    const input = document.createElement('input');
    input.setAttribute('is', 'emby-input');
    input.setAttribute('label', label);
    input.setAttribute('aria-label', label);
    input.type = 'text';
    input.value = value;
    container.append(input);
    return { container, input };
}

function createRemoveButton() {
    const button = document.createElement('button');
    button.setAttribute('is', 'emby-button');
    button.type = 'button';
    button.className = 'raised fmRemove';
    button.textContent = t('config.remove');
    return button;
}

export default function (view) {
    const form = view.querySelector('.fmForm');
    const list = view.querySelector('.fmRoots');
    const noRoots = view.querySelector('.fmNoRoots');
    const errorBox = view.querySelector('.fmError');
    const warningBox = view.querySelector('.fmWarning');
    const addButton = view.querySelector('.fmAdd');
    const saveButton = view.querySelector('.fmSave');
    const retention = view.querySelector('.fmRetention');
    const maxUpload = view.querySelector('.fmMaxUpload');
    const maxExtract = view.querySelector('.fmMaxExtract');
    const scanAfterChanges = view.querySelector('.fmScanAfterChanges');
    // The labels are functions: the strings are not loaded yet.
    const numberFields = [
        { input: retention, label: () => t('config.retentionName') },
        { input: maxUpload, label: () => t('config.maxUploadName') },
        { input: maxExtract, label: () => t('config.maxExtractName') }
    ];
    let config = null;
    let rows = [];

    function showError(message) {
        errorBox.textContent = message;
        errorBox.hidden = !message;
        if (message) {
            errorBox.scrollIntoView({ block: 'nearest' });
        }
    }

    function showWarning(message) {
        warningBox.textContent = message;
        warningBox.hidden = !message;
        if (message) {
            warningBox.scrollIntoView({ block: 'nearest' });
        }
    }

    function updateEmptyState() {
        noRoots.hidden = rows.length > 0;
    }

    function addRow(root) {
        const element = document.createElement('div');
        element.className = 'fmRoot';
        const name = createTextField(t('common.name'), root.Name, 'fmRootName');
        const path = createTextField(t('config.serverPath'), root.Path, 'fmRootPath');
        const remove = createRemoveButton();
        const row = { id: root.Id, element, name: name.input, path: path.input };

        remove.addEventListener('click', () => {
            element.remove();
            rows = rows.filter((other) => other !== row);
            updateEmptyState();
            addButton.focus();
        });

        element.append(name.container, path.container, remove);
        list.append(element);
        rows.push(row);
        updateEmptyState();
        return row;
    }

    function render() {
        rows = [];
        list.replaceChildren();
        (config.Roots || []).forEach(addRow);
        updateEmptyState();
        retention.value = String(config.TrashRetentionDays ?? 30);
        maxUpload.value = String(config.MaxUploadSizeMiB ?? 0);
        maxExtract.value = String(config.MaxExtractSizeMiB ?? 51200);
        scanAfterChanges.checked = config.ScanLibraryAfterChanges ?? true;
    }

    function validate() {
        const errors = [];
        const seenPaths = new Set();
        rows.forEach((row, index) => {
            const name = row.name.value.trim();
            const path = row.path.value.trim();
            const number = index + 1;
            let pathError = '';

            if (!path) {
                pathError = t('config.pathRequired', { number });
            } else if (!ABSOLUTE_PATH.test(path)) {
                pathError = t('config.pathAbsolute', { number });
            } else if (seenPaths.has(comparablePath(path))) {
                pathError = t('config.pathDuplicate', { number });
            }

            seenPaths.add(comparablePath(path));
            row.name.setAttribute('aria-invalid', String(!name));
            row.path.setAttribute('aria-invalid', String(Boolean(pathError)));

            if (!name) {
                errors.push(t('config.nameRequired', { number }));
            }

            if (pathError) {
                errors.push(pathError);
            }
        });
        numberFields.forEach(({ input, label }) => {
            const value = input.value.trim();
            const valid = DIGITS.test(value) && Number(value) <= MAX_INTEGER;
            input.setAttribute('aria-invalid', String(!valid));
            if (!valid) {
                errors.push(t('config.wholeNumber', { field: label() }));
            }
        });
        return errors;
    }

    async function load() {
        config = null;
        saveButton.disabled = true;
        addButton.disabled = true;
        showError('');
        showWarning('');
        Dashboard.showLoadingMsg();
        try {
            config = await ApiClient.getPluginConfiguration(PLUGIN_ID);
            render();
            saveButton.disabled = false;
            addButton.disabled = false;
        } catch (error) {
            showError(await errorMessage(error));
        } finally {
            Dashboard.hideLoadingMsg();
        }
    }

    async function save() {
        const errors = validate();
        showError(errors.join('\n'));
        showWarning('');
        if (errors.length > 0) {
            return;
        }

        config.Roots = rows.map((row) => ({
            Id: row.id,
            Name: row.name.value.trim(),
            Path: row.path.value.trim()
        }));
        showWarning(overlappingRoots(config.Roots)
            .map(([first, second]) => t('config.rootsOverlap', { first: first.Name, second: second.Name }))
            .join('\n'));
        config.TrashRetentionDays = Number(retention.value);
        config.MaxUploadSizeMiB = Number(maxUpload.value);
        config.MaxExtractSizeMiB = Number(maxExtract.value);
        config.ScanLibraryAfterChanges = scanAfterChanges.checked;

        saveButton.disabled = true;
        Dashboard.showLoadingMsg();
        try {
            const result = await ApiClient.updatePluginConfiguration(PLUGIN_ID, config);
            Dashboard.processPluginConfigurationUpdateResult(result);
        } catch (error) {
            Dashboard.hideLoadingMsg();
            showError(await errorMessage(error));
        } finally {
            saveButton.disabled = false;
        }
    }

    addButton.addEventListener('click', () => {
        addRow({ Id: createId(), Name: '', Path: '' }).name.focus();
    });

    form.addEventListener('submit', (event) => {
        event.preventDefault();
        if (config) {
            save();
        }
    });

    view.addEventListener('viewshow', async () => {
        await loadStrings();
        localizeDocument(view);
        load();
    });
}
