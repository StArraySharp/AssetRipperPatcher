import { api } from './api.js';
import { i18n } from './i18n.js';

const $ = id => document.getElementById(id);
const t = key => i18n.t(key);
const keyOf = row => JSON.stringify([row.collectionPath, row.pathIdText]);

export function createSelection({ preview, clearPreview, busy, started, notify }) {
    const chosen = new Map();
    const dialog = $('selection-dialog');
    const type = $('selection-type');
    const format = $('selection-format');
    const path = $('selection-path');
    const error = $('selection-error');
    const save = $('selection-save');
    const deps = $('selection-deps');
    let page = [];
    let anchor = -1;
    let version = null;

    function repaint() {
        for (const tr of $('asset-rows').rows) {
            const selected = chosen.has(tr.dataset.key);
            tr.classList.toggle('is-selected', selected);
            tr.setAttribute('aria-selected', String(selected));
        }
        $('selection-actions').hidden = !chosen.size;
        $('selection-count').textContent = chosen.size.toLocaleString();
    }

    function reset() {
        chosen.clear();
        anchor = -1;
        dialog.close();
        clearPreview();
        repaint();
    }

    function choose(index, event, context = false) {
        const row = page[index];
        const key = keyOf(row);
        if (context && chosen.has(key)) return;
        const toggle = event.ctrlKey || event.metaKey;
        if (!toggle) chosen.clear();
        if (event.shiftKey && anchor >= 0) {
            for (const item of page.slice(Math.min(anchor, index), Math.max(anchor, index) + 1)) {
                chosen.set(keyOf(item), item);
            }
        } else {
            if (toggle && !context && chosen.has(key)) chosen.delete(key);
            else chosen.set(key, row);
            anchor = index;
        }
        repaint();
        if (!context && !toggle && !event.shiftKey) preview(row);
        else clearPreview();
    }

    function targets() {
        return [...chosen.values()].filter(row => !type.value || row.className === type.value);
    }

    function updateFormats() {
        const rows = targets();
        const common = rows[0].exportFormats.filter(id => rows.every(row => row.exportFormats.includes(id)));
        common.push('project');
        if (rows.some(row => row.exportFormats[0] !== rows[0].exportFormats[0])) common.unshift('auto');
        format.replaceChildren(...common.map(id => new Option(i18n.t('selection.' + id, id.toUpperCase()), id)));
        deps.checked = false;
        save.textContent = t('export.start') + ' (' + rows.length + ')';
        const names = rows.slice(0, 3).map(row => row.name || '#' + row.pathIdText).join(' · ');
        $('selection-names').textContent = names + (rows.length > 3 ? ' …' : '');
        $('selection-names').title = $('selection-names').textContent;
        error.hidden = true;
    }

    function open(event) {
        if (!chosen.size) return;
        if (busy()) return notify(t('selection.busy'));
        const counts = new Map();
        for (const row of chosen.values()) counts.set(row.className, (counts.get(row.className) || 0) + 1);
        type.replaceChildren();
        if (counts.size > 1) type.add(new Option(t('browse.allClasses') + ' (' + chosen.size + ')', ''));
        for (const [name, count] of counts) type.add(new Option(name + ' (' + count + ')', name));
        type.disabled = counts.size === 1;
        updateFormats();
        dialog.showModal();
        const rect = dialog.getBoundingClientRect();
        const mouse = event.type === 'contextmenu';
        const x = mouse ? event.clientX : (innerWidth - rect.width) / 2;
        const y = mouse ? event.clientY : (innerHeight - rect.height) / 2;
        dialog.style.left = Math.max(12, Math.min(x, innerWidth - rect.width - 12)) + 'px';
        dialog.style.top = Math.max(12, Math.min(y, innerHeight - rect.height - 12)) + 'px';
        format.focus();
    }

    function showError(message) {
        error.textContent = message;
        error.hidden = false;
        error.scrollIntoView({ block: 'nearest' });
    }

    type.addEventListener('change', updateFormats);
    format.addEventListener('change', () => { deps.checked = format.value === 'project'; });
    $('export-selection').addEventListener('click', open);
    $('clear-selection').addEventListener('click', reset);
    $('selection-cancel').addEventListener('click', () => dialog.close());
    dialog.addEventListener('click', event => {
        if (event.target !== dialog) return;
        const rect = dialog.getBoundingClientRect();
        if (event.clientX < rect.left || event.clientX > rect.right ||
            event.clientY < rect.top || event.clientY > rect.bottom) dialog.close();
    });
    $('selection-browse').addEventListener('click', async () => {
        try {
            const result = await api.pickFolder(t('dialog.pickOutput'));
            if (result.unsupported) path.focus();
            else if (!result.canceled && result.paths?.length) path.value = result.paths[0];
        } catch (e) { showError(e.message); }
    });
    save.addEventListener('click', async () => {
        if (!path.value.trim()) {
            showError(t('export.needPath'));
            path.focus();
            return;
        }
        save.disabled = true;
        try {
            await api.exportAssets(path.value.trim(), format.value, targets(), deps.checked);
            dialog.close();
            started();
        } catch (e) { showError(e.message); }
        finally { save.disabled = false; }
    });

    return {
        reset,
        focus(row) {
            chosen.clear();
            chosen.set(keyOf(row), row);
            anchor = -1;
            repaint();
        },
        setPage(rows) {
            if (rows.length && version !== rows[0].catalogVersion) {
                reset();
                version = rows[0].catalogVersion;
            }
            page = rows;
            anchor = -1;
        },
        bindRow(tr, index) {
            tr.dataset.key = keyOf(page[index]);
            tr.classList.toggle('is-selected', chosen.has(tr.dataset.key));
            tr.addEventListener('mousedown', event => {
                if (event.shiftKey || event.ctrlKey || event.metaKey) event.preventDefault();
            });
            tr.addEventListener('click', event => choose(index, event));
            tr.addEventListener('contextmenu', event => {
                event.preventDefault();
                choose(index, event, true);
                open(event);
            });
        },
    };
}
