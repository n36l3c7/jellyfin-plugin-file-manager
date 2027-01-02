// Translations of the plugin pages. Each language is a flat JSON file in Web/strings,
// served as the plugin page "filemanagerstrings-<tag>". en.json is the reference.
const LANGUAGES = ['en', 'it'];
const REFERENCE = 'en';
// Codes the server uses for several reasons: the translation alone would lose which one.
const DETAILED_ERRORS = ['Unsupported', 'InvalidName', 'InvalidPath', 'IoError', 'TooLarge'];
const PLACEHOLDER = /\{(\w+)\}/g;
const ATTRIBUTES = [
    ['data-i18n-title', 'title'],
    ['data-i18n-aria-label', 'aria-label'],
    ['data-i18n-placeholder', 'placeholder']
];

const tables = new Map();
let english = {};
let strings = {};
let language = REFERENCE;
let chosenLocale = REFERENCE;

// The language of the Jellyfin user first, then those of the browser.
// The matched tag keeps its region for dates and numbers.
function selectLanguage() {
    for (const tag of [document.documentElement.lang, ...navigator.languages]) {
        const lower = (tag || '').toLowerCase();
        const match = LANGUAGES.find((candidate) => candidate.toLowerCase() === lower)
            ?? LANGUAGES.find((candidate) => candidate.toLowerCase() === lower.split('-')[0]);
        if (match) {
            return { match, locale: tag };
        }
    }

    return { match: REFERENCE, locale: REFERENCE };
}

function fetchTable(tag) {
    let table = tables.get(tag);
    if (!table) {
        table = fetch(ApiClient.getUrl('web/ConfigurationPage', { name: `filemanagerstrings-${tag}` }))
            .then(async (response) => {
                if (!response.ok) {
                    throw new Error(`The server returned status ${response.status}.`);
                }

                return JSON.parse(await response.text());
            })
            .catch((error) => {
                // The next call tries again; until then the fallbacks are shown.
                tables.delete(tag);
                console.warn(`The "${tag}" strings are not available.`, error);
                return {};
            });
        tables.set(tag, table);
    }

    return table;
}

// Never rejects. Files are fetched once for the life of the application.
export async function loadStrings() {
    const { match, locale } = selectLanguage();
    const [reference, translation] = await Promise.all([fetchTable(REFERENCE), fetchTable(match)]);
    english = reference;
    strings = translation;
    language = match;
    chosenLocale = locale;
}

// The locale to format dates and numbers with.
export function getLocale() {
    return chosenLocale;
}

export function hasString(key) {
    return Object.hasOwn(strings, key) || Object.hasOwn(english, key);
}

export function t(key, params = {}) {
    let text = key;
    if (Object.hasOwn(strings, key)) {
        text = strings[key];
    } else if (Object.hasOwn(english, key)) {
        text = english[key];
    }

    return text.replace(PLACEHOLDER, (placeholder, name) => (Object.hasOwn(params, name) ? params[name] : placeholder));
}

// Picks "<key>.one", "<key>.other" and so on; {count} is the formatted number.
export function tn(baseKey, count, params = {}) {
    const category = new Intl.PluralRules(language).select(count);
    const key = hasString(`${baseKey}.${category}`) ? `${baseKey}.${category}` : `${baseKey}.other`;
    return t(key, { count: count.toLocaleString(chosenLocale), ...params });
}

// The text for a server error, or '' when there is none. Server details are in English: they
// are shown as they are to English users, and next to the translation where it needs them.
export function describeServerError(code, detail) {
    const key = `error.${code}`;
    if ((language === REFERENCE && detail) || !hasString(key)) {
        return detail || '';
    }

    return detail && DETAILED_ERRORS.includes(code) && language !== REFERENCE ? `${t(key)} (${detail})` : t(key);
}

// Translates static markup. Without a translation the text in the HTML stays.
export function localizeDocument(root) {
    root.querySelectorAll('[data-i18n]').forEach((element) => {
        const key = element.getAttribute('data-i18n');
        if (hasString(key)) {
            element.textContent = t(key);
        }
    });
    ATTRIBUTES.forEach(([source, target]) => {
        root.querySelectorAll(`[${source}]`).forEach((element) => {
            const key = element.getAttribute(source);
            if (hasString(key)) {
                element.setAttribute(target, t(key));
            }
        });
    });
    // emby-input and emby-select show their "label" attribute in a label element of their own.
    root.querySelectorAll('[data-i18n-label]').forEach((element) => {
        const key = element.getAttribute('data-i18n-label');
        if (!hasString(key)) {
            return;
        }

        element.setAttribute('label', t(key));
        if (element.previousElementSibling?.tagName === 'LABEL') {
            element.previousElementSibling.textContent = t(key);
        }
    });
}
