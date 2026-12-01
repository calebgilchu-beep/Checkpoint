/* Checkpoint — formato .checkpoint: contraseña, opciones del archivo, historial de versiones e icono propio.
   Se carga antes de app.js y solo usa sus funciones (S, h, $, Host, tr…) cuando se llama, nunca al cargar. */
'use strict';

const CK_SIZES = [16, 32, 48, 64, 128, 256];

/** Icono de marca del tipo de archivo (recientes, continuar, bienvenida). */
function fileIcon(path) {
  return /\.checkpoint$/i.test(path || '') ? 'icons/checkpoint.svg' : /\.(md|markdown)$/i.test(path || '') ? 'icons/markdown.svg' : 'icons/text.svg';
}

/** Texto de la barra de estado para un .checkpoint. */
function ckStatusText() {
  const ck = S.ck || {};
  const bits = ['Checkpoint (.checkpoint)', ck.hasPassword ? 'con contraseña' : 'sin contraseña'];
  if (ck.versions) bits.push(plural(ck.versions, 'versión guardada', 'versiones guardadas'));
  return bits.map(b => tr(b)).join(' · ');
}

/** Pone el icono propio de la lista en la barra superior (o el mando de siempre). */
function renderAppMark() {
  const m = document.querySelector('.appname__mark');
  if (!m) return;
  if (m.dataset.def == null) m.dataset.def = m.innerHTML;
  const url = S.doc && S.ck?.icon;
  if (url) { m.replaceChildren(h('img', { src: url, alt: '', class: 'appname__img' })); m.classList.add('has-img'); }
  else { m.innerHTML = m.dataset.def; m.classList.remove('has-img'); }
}

// ───────────────────────────── Contraseña al abrir ─────────────────────────────
/** Pide la contraseña de un .checkpoint cifrado. Devuelve el resultado de file.open o null si se cancela. */
async function askPassword(path) {
  const dlg = $('#dlgPwd');
  const name = path.split(/[\\/]/).pop();
  const inp = h('input', { id: 'pwdInput', type: 'password', autocomplete: 'off', required: true, 'aria-describedby': 'pwdErr' });
  const err = h('span', { class: 'err', id: 'pwdErr', role: 'alert' });
  const showCb = h('input', { type: 'checkbox', id: 'pwdShow', class: 'm-check', onchange: () => { inp.type = showCb.checked ? 'text' : 'password'; } });
  const ok = h('button', { class: 'btn btn--primary', type: 'submit', id: 'pwdOk' }, icon('folder-open'), 'Abrir');
  const form = h('form', { method: 'dialog' },
    h('div', { class: 'dlg__head' }, h('h2', { id: 'pwdTitle' }, 'Lista protegida')),
    h('div', { class: 'dlg__body' },
      h('p', { class: 'lead', id: 'pwdLead' }, tr('«{}» está protegida con contraseña.').replace('{}', name)),
      h('p', { class: 'resume__path', title: path }, h('img', { class: 'brand', src: 'icons/checkpoint.svg', alt: '' }), h('span', { text: path })),
      h('div', { class: 'field' }, h('label', { for: 'pwdInput' }, 'Contraseña'), inp, err),
      h('label', { class: 'inline', for: 'pwdShow', style: 'cursor:pointer' }, showCb, 'Mostrar la contraseña')),
    h('div', { class: 'dlg__foot' },
      h('button', { class: 'btn btn--secondary', type: 'button', onclick: () => dlg.close('cancel') }, 'Cancelar'), ok));
  dlg.replaceChildren(form);
  return new Promise(res => {
    let result = null;
    form.addEventListener('submit', async ev => {
      ev.preventDefault();
      if (!inp.value) return;
      err.textContent = ''; ok.disabled = true;
      try {
        const r = await Host.call('file.open', { path, password: inp.value });
        if (r && !r.needPassword) { result = r; dlg.close('ok'); return; }
        err.textContent = tr('Falta la contraseña.');
      } catch (e) { err.textContent = tr(e.message); inp.select(); }
      ok.disabled = false; inp.focus();
    });
    dlg.returnValue = '';
    dlg.onclose = () => res(result);
    dlg.showModal();
    inp.focus();
  });
}

// ───────────────────────────── Opciones del archivo ─────────────────────────────
/** Asigna las opciones elegidas a la lista (con Deshacer) y aplica el icono. o = resultado de openCkOptions. */
async function ckApply(o) {
  let iconUrl;
  if (o.icon !== undefined) {
    const r = await Host.call('checkpoint.icon.set', o.icon === null ? { clear: true } : { pngs: o.icon.pngs });
    iconUrl = r.icon;
  }
  mutate('opciones del archivo', () => {
    const ls = S.doc.listSettings = { ...(S.doc.listSettings || {}), ...o.settings };
    if (o.icon !== undefined) { ls.iconRev = (ls.iconRev || 0) + 1; ls.hasIcon = iconUrl != null; }
  });
  if (o.icon !== undefined) { S.ck = { ...(S.ck || {}), icon: iconUrl }; renderAppMark(); }
}

/**
 * Diálogo de opciones del .checkpoint. first = se abre al «Guardar como .checkpoint».
 * Devuelve { settings, pwd, icon } o null. pwd: undefined = sin cambios, texto = nueva contraseña, null = quitarla.
 * icon: undefined = sin cambios, null = quitarlo, { pngs, preview } = nuevo.
 */
function openCkOptions({ first = false } = {}) {
  const dlg = $('#dlgCk');
  const ls = S.doc?.listSettings || {};
  const hasPwd = !!S.ck?.hasPassword;
  // La contraseña se elige al guardar como .checkpoint o con el archivo ya en ese formato
  const showPwd = first || S.kind === 'checkpoint';
  let icon = undefined, iconPreview = S.ck?.icon || null;

  const mode = h('select', { id: 'ckPwdMode' },
    h('option', { value: 'keep' }, hasPwd ? 'Mantener la contraseña actual' : 'Sin contraseña'),
    h('option', { value: 'set' }, hasPwd ? 'Cambiar la contraseña…' : 'Poner una contraseña…'),
    hasPwd ? h('option', { value: 'remove' }, 'Quitar la contraseña') : null);
  const p1 = h('input', { id: 'ckPwd1', type: 'password', autocomplete: 'new-password' });
  const p2 = h('input', { id: 'ckPwd2', type: 'password', autocomplete: 'new-password' });
  const pErr = h('span', { class: 'err', id: 'ckPwdErr', role: 'alert' });
  const pBox = h('div', { class: 'row2', hidden: true }, h('div', { class: 'field' }, h('label', { for: 'ckPwd1' }, 'Contraseña nueva'), p1), h('div', { class: 'field' }, h('label', { for: 'ckPwd2' }, 'Repítela'), p2));
  mode.onchange = () => { pBox.hidden = mode.value !== 'set'; pErr.textContent = ''; if (!pBox.hidden) p1.focus(); };

  const coversOn = !!S.settings.covers;
  const embed = h('input', { type: 'checkbox', id: 'ckEmbed', class: 'm-check', checked: !!ls.embedCovers, disabled: !coversOn });
  const hist = h('select', { id: 'ckHist' }, ...[5, 10, 20, 30, 50].map(n => h('option', { value: String(n), selected: n === (ls.historyMax || 20) }, `${n}`)));
  const view = h('select', { id: 'ckView' },
    h('option', { value: '', selected: !ls.view }, 'La de Ajustes'),
    h('option', { value: 'grid', selected: ls.view === 'grid' }, 'Cuadrícula'),
    h('option', { value: 'list', selected: ls.view === 'list' }, 'Lista'));
  const notes = h('textarea', { id: 'ckNotes', rows: 3, maxlength: 4000, spellcheck: 'false' });
  notes.value = ls.notes || '';

  const prev = h('span', { class: 'ckicon__prev', 'aria-hidden': 'true' });
  const iconInfo = h('span', { class: 'hint', id: 'ckIconInfo', role: 'status' });
  const btnPick = h('button', { class: 'btn btn--secondary', type: 'button', id: 'ckIconPick' }, icon_('image'), 'Elegir imagen…');
  const btnClear = h('button', { class: 'btn btn--ghost', type: 'button', id: 'ckIconClear' }, 'Quitar');
  const btnExp = h('button', { class: 'btn btn--ghost', type: 'button', id: 'ckIconExp' }, icon_('download'), 'Exportar .ico');
  const paintIcon = () => {
    prev.replaceChildren(iconPreview ? h('img', { src: iconPreview, alt: '' }) : h('img', { src: 'icons/checkpoint.svg', alt: '', class: 'dim' }));
    btnClear.hidden = !iconPreview;
    btnExp.hidden = !(S.ck?.icon && icon === undefined);
    iconInfo.textContent = tr(icon === undefined ? (iconPreview ? 'Icono propio de esta lista.' : 'Sin icono propio: se usa el de Checkpoint.') : 'Se guardará al aceptar.');
  };
  btnPick.onclick = async () => {
    const r = await openIconEditor();
    if (r) { icon = r; iconPreview = r.preview; paintIcon(); }
    btnPick.focus();
  };
  btnClear.onclick = () => { icon = null; iconPreview = null; paintIcon(); btnPick.focus(); };
  btnExp.onclick = async () => {
    try { const r = await Host.call('checkpoint.icon.export'); if (r?.path) toast(`Icono guardado en ${r.path}`); }
    catch (e) { toast(e.message); }
  };
  paintIcon();

  const form = h('form', { method: 'dialog' },
    h('div', { class: 'dlg__head' }, h('h2', { id: 'ckTitle' }, first ? 'Guardar como .checkpoint' : 'Opciones del archivo .checkpoint')),
    h('div', { class: 'dlg__body' },
      h('p', { class: 'lead', id: 'ckLead', style: 'font-size:13.5px' }, 'Un .checkpoint guarda tu lista comprimida y cifrada, con versiones anteriores, portadas e icono propios. Checkpoint lo abre directamente y puedes convertirlo a .txt o .md cuando quieras con «Guardar como».'),
      !showPwd ? null : h('fieldset', { class: 'ckset' }, h('legend', null, 'Protección'),
        h('div', { class: 'field' }, h('label', { for: 'ckPwdMode' }, 'Contraseña'), mode),
        pBox, pErr,
        h('span', { class: 'hint' }, 'Sin contraseña el archivo va ofuscado, no protegido: se abre en cualquier PC con Checkpoint. Con contraseña (AES-256) solo se abre con ella y, si la olvidas, no hay forma de recuperar la lista.')),
      h('fieldset', { class: 'ckset' }, h('legend', null, 'Icono del archivo'),
        h('div', { class: 'ckicon' }, prev, h('div', { class: 'ckicon__side' }, h('div', { class: 'ckicon__btns' }, btnPick, btnClear, btnExp), iconInfo)),
        h('span', { class: 'hint' }, 'Elige una imagen cuadrada o recórtala aquí. Se guarda como .ico dentro del archivo y se ve en la barra superior de Checkpoint; con «Exportar .ico» puedes usarlo como icono de un acceso directo.')),
      h('fieldset', { class: 'ckset' }, h('legend', null, 'Dentro del archivo'),
        h('label', { class: 'inline', for: 'ckEmbed', style: 'cursor:pointer' }, embed, 'Guardar las portadas dentro del archivo'),
        h('span', { class: 'hint' }, coversOn ? 'La lista se ve igual en otro PC, sin internet ni claves. Hace el archivo más grande (máx. 8 MB de portadas).' : 'Activa las portadas en Ajustes para poder incrustarlas.'),
        h('div', { class: 'row2' },
          h('div', { class: 'field' }, h('label', { for: 'ckHist' }, 'Versiones anteriores que se conservan'), hist),
          h('div', { class: 'field' }, h('label', { for: 'ckView' }, 'Vista de esta lista'), view)),
        h('div', { class: 'field' }, h('label', { for: 'ckNotes' }, 'Notas privadas de la lista'), notes,
          h('span', { class: 'hint' }, 'Solo se guardan en el .checkpoint; no salen en el .txt ni en el .md.')))),
    h('div', { class: 'dlg__foot' },
      h('button', { class: 'btn btn--secondary', type: 'button', onclick: () => dlg.close('cancel') }, 'Cancelar'),
      h('button', { class: 'btn btn--primary', type: 'submit', id: 'ckOk' }, first ? 'Continuar' : 'Aceptar')));
  dlg.replaceChildren(form);
  return new Promise(res => {
    let result = null;
    form.addEventListener('submit', ev => {
      ev.preventDefault();
      let pwd;
      if (!showPwd) { /* sin cambios */ } else if (mode.value === 'set') {
        if (p1.value.length < 4) { pErr.textContent = tr('Usa al menos 4 caracteres.'); p1.focus(); return; }
        if (p1.value !== p2.value) { pErr.textContent = tr('Las dos contraseñas no coinciden.'); p2.focus(); return; }
        pwd = p1.value;
      } else if (mode.value === 'remove') pwd = null;
      result = {
        settings: { embedCovers: embed.checked, historyMax: parseInt(hist.value, 10) || 20, view: view.value || null, notes: notes.value.trim() || null },
        pwd, icon
      };
      dlg.close('ok');
    });
    dlg.returnValue = '';
    dlg.onclose = () => res(result);
    dlg.showModal();
    (showPwd ? mode : btnPick).focus();
  });
}
const icon_ = n => icon(n);

/** Entradas del menú «Guardar como»: opciones e historial. */
async function ckAction(what) {
  if (!S.doc) return;
  if (what === 'options') {
    const o = await openCkOptions();
    if (!o) return;
    await ckApply(o);
    if (o.pwd !== undefined) await save(null, { pwd: o.pwd });
    else if (S.kind !== 'checkpoint') toast('Se aplicará al guardar como .checkpoint.');
  } else if (what === 'history') openHistory();
}

/** Argumentos extra de file.save para un .checkpoint (contraseña y portadas). */
function ckSaveArgs(extra = {}) {
  const a = {};
  if (extra.pwd === null) a.removePassword = true;
  else if (typeof extra.pwd === 'string') a.password = extra.pwd;
  if (S.doc.listSettings?.embedCovers && S.settings.covers) {
    const files = {};
    for (const { e } of allEntries()) {
      const k = coverKey(e), url = S.covers.get(k);
      if (!url) continue;
      const f = decodeURIComponent(url.split('?')[0].split('/').pop() || '');
      if (f) files[k] = f;
    }
    a.coverFiles = files;
  }
  return a;
}

// ───────────────────────────── Historial de versiones ─────────────────────────────
async function openHistory() {
  const dlg = $('#dlgHist');
  let r;
  try { r = await Host.call('checkpoint.history'); } catch (e) { toast(e.message); return; }
  const fmt = ts => new Date(ts).toLocaleString(I18N.locale || undefined, { dateStyle: 'medium', timeStyle: 'short' });
  const rows = (r.versions || []).map(v => h('li', { class: 'hist__row' },
    h('div', { class: 'hist__what' }, h('b', { class: 'mono' }, fmt(v.ts)), h('span', { class: 'muted' }, plural(v.games, 'juego', 'juegos'))),
    h('div', { class: 'hist__acts' },
      h('button', { class: 'btn btn--secondary btn--sm', type: 'button', onclick: () => restoreVersion(v, dlg, fmt) }, icon('refresh-cw', 'i i--sm'), 'Restaurar'),
      h('button', { class: 'btn btn--ghost btn--sm', type: 'button', title: 'Exportar esta versión a un .txt', onclick: () => exportVersion(v.id, 'txt') }, '.txt'),
      h('button', { class: 'btn btn--ghost btn--sm', type: 'button', title: 'Exportar esta versión a un .md', onclick: () => exportVersion(v.id, 'md') }, '.md'))));
  dlg.replaceChildren(h('form', { method: 'dialog' },
    h('div', { class: 'dlg__head' }, h('h2', { id: 'histTitle' }, 'Historial de versiones')),
    h('div', { class: 'dlg__body' },
      h('p', { class: 'lead', id: 'histLead', style: 'font-size:13.5px' }, 'Cada vez que guardas con cambios, la versión anterior queda dentro del archivo. Restaurar sustituye la lista actual y se puede deshacer.'),
      rows.length ? h('ul', { class: 'hist', 'aria-labelledby': 'histTitle' }, ...rows) : h('p', { class: 'muted' }, 'Todavía no hay versiones anteriores: aparecerán al guardar cambios.')),
    h('div', { class: 'dlg__foot' }, h('button', { class: 'btn btn--secondary', type: 'button', onclick: () => dlg.close() }, 'Cerrar'))));
  dlg.showModal();
  (dlg.querySelector('.hist__acts button') || dlg.querySelector('.dlg__foot button')).focus();
}
async function restoreVersion(v, dlg, fmt) {
  const c = await confirmDlg('¿Restaurar esta versión?', tr('La lista actual se sustituirá por la versión del {}. Puedes deshacerlo con Ctrl+Z.').replace('{}', fmt(v.ts)),
    [{ label: 'Cancelar', value: 'cancel' }, { label: 'Restaurar', value: 'ok', primary: true }]);
  if (c !== 'ok') return;
  try {
    const r = await Host.call('checkpoint.restore', { id: v.id, doc: S.doc });
    mutate('restaurar versión', () => { S.doc = r.doc; S.sec = Math.min(S.sec, Math.max(0, S.doc.sections.length - 1)); S.selected = null; });
    dlg.close();
    toast('Versión restaurada. Guarda para conservarla.', { label: 'Deshacer', fn: undo });
  } catch (e) { toast(e.message); }
}
async function exportVersion(id, as) {
  try { const r = await Host.call('checkpoint.exportVersion', { id, as }); if (r?.path) toast(`Versión exportada a ${r.path}`); }
  catch (e) { toast(e.message); }
}

// ───────────────────────────── Editor del icono (recortar y estirar) ─────────────────────────────
/**
 * Elegir una imagen (png, jpg, webp, gif, bmp, svg…) y dejarla cuadrada: arrastrar para mover, zoom, o «Estirar» para
 * ajustarla al cuadrado deformándola. Devuelve { pngs: [data URL por tamaño], preview } o null.
 */
function openIconEditor() {
  const dlg = $('#dlgIcon');
  const STAGE = 288;
  let img = null;
  const st = { mode: 'crop', zoom: 1, px: 0, py: 0 };      // px, py: desplazamiento como fracción del lado

  const stage = h('canvas', { id: 'icStage', width: STAGE, height: STAGE, class: 'iconedit__stage', tabindex: '0', role: 'application',
    'aria-label': 'Vista previa del icono. Arrastra para mover la imagen; flechas para moverla; más y menos para el zoom.' });
  const small = [64, 32, 16].map(n => h('canvas', { width: n, height: n, class: 'iconedit__small', 'aria-hidden': 'true' }));
  const file = h('input', { type: 'file', accept: 'image/*', id: 'icFile', class: 'sr-only', tabindex: '-1' });
  const zoom = h('input', { type: 'range', id: 'icZoom', min: '0.2', max: '4', step: '0.01', value: '1', disabled: true });
  const msg = h('span', { class: 'hint', id: 'icMsg', role: 'status', 'aria-live': 'polite' }, 'Elige una imagen cuadrada o de cualquier tamaño: podrás recortarla aquí.');
  const mCrop = h('input', { type: 'radio', name: 'icMode', id: 'icModeCrop', checked: true, class: 'm-radio' });
  const mStretch = h('input', { type: 'radio', name: 'icMode', id: 'icModeStretch', class: 'm-radio' });
  const ok = h('button', { class: 'btn btn--primary', type: 'submit', id: 'icOk', disabled: true }, 'Usar esta imagen');
  const pick = h('button', { class: 'btn btn--secondary', type: 'button', id: 'icPick', onclick: () => file.click() }, icon('image'), 'Elegir imagen…');
  const reset = h('button', { class: 'btn btn--ghost', type: 'button', id: 'icReset', disabled: true }, 'Restablecer');

  // Dibuja la imagen en un cuadrado de «size» px con la posición y el zoom actuales
  const draw = (ctx, size) => {
    ctx.clearRect(0, 0, size, size);
    if (!img) return;
    ctx.imageSmoothingEnabled = true; ctx.imageSmoothingQuality = 'high';
    if (st.mode === 'stretch') { ctx.drawImage(img, 0, 0, size, size); return; }
    const iw = img.naturalWidth || img.width, ih = img.naturalHeight || img.height;
    const sc = Math.max(size / iw, size / ih) * st.zoom;       // 1 = rellena el cuadrado; menos de 1 deja bordes transparentes
    const w = iw * sc, hh = ih * sc;
    ctx.drawImage(img, size / 2 - w / 2 + st.px * size, size / 2 - hh / 2 + st.py * size, w, hh);
  };
  const paint = () => {
    const c = stage.getContext('2d');
    draw(c, STAGE);
    small.forEach(cv => { const g = cv.getContext('2d'); draw(g, cv.width); });
    zoom.disabled = !img || st.mode === 'stretch';
    reset.disabled = !img;
    ok.disabled = !img;
  };
  const setZoom = z => { st.zoom = Math.min(4, Math.max(0.2, z)); zoom.value = String(st.zoom); paint(); };

  const load = f => {
    if (!f) return;
    if (!/^image\//.test(f.type) || f.size > 25 * 1024 * 1024) { msg.textContent = tr('Ese archivo no es una imagen válida (máx. 25 MB).'); return; }
    const fr = new FileReader();
    fr.onload = () => {
      const im = new Image();
      im.onload = () => {
        img = im; st.zoom = 1; st.px = 0; st.py = 0; zoom.value = '1';
        msg.textContent = tr(Math.abs(im.naturalWidth - im.naturalHeight) < 2 ? 'Imagen cuadrada: se usa entera.' : 'Mueve y ajusta el zoom, o usa «Estirar» para encajarla en el cuadrado.');
        paint(); stage.focus();
      };
      im.onerror = () => { msg.textContent = tr('No se pudo leer esa imagen.'); };
      im.src = fr.result;
    };
    fr.onerror = () => { msg.textContent = tr('No se pudo leer esa imagen.'); };
    fr.readAsDataURL(f);
  };
  file.onchange = () => load(file.files[0]);
  zoom.oninput = () => setZoom(parseFloat(zoom.value));
  mCrop.onchange = mStretch.onchange = () => { st.mode = mStretch.checked ? 'stretch' : 'crop'; paint(); };
  reset.onclick = () => { st.zoom = 1; st.px = 0; st.py = 0; zoom.value = '1'; paint(); };

  // Arrastrar con el ratón o el dedo
  let drag = null;
  stage.addEventListener('pointerdown', ev => {
    if (!img || st.mode === 'stretch') return;
    drag = { x: ev.clientX, y: ev.clientY, px: st.px, py: st.py };
    stage.setPointerCapture(ev.pointerId);
  });
  stage.addEventListener('pointermove', ev => {
    if (!drag) return;
    const r = stage.getBoundingClientRect();
    st.px = Math.max(-1, Math.min(1, drag.px + (ev.clientX - drag.x) / r.width));
    st.py = Math.max(-1, Math.min(1, drag.py + (ev.clientY - drag.y) / r.height));
    paint();
  });
  const endDrag = () => { drag = null; };
  stage.addEventListener('pointerup', endDrag); stage.addEventListener('pointercancel', endDrag);
  stage.addEventListener('wheel', ev => { if (!img) return; ev.preventDefault(); setZoom(st.zoom * (ev.deltaY < 0 ? 1.08 : 1 / 1.08)); }, { passive: false });
  stage.addEventListener('keydown', ev => {
    if (!img) return;
    const step = ev.shiftKey ? 0.1 : 0.02;
    const k = { ArrowLeft: [-step, 0], ArrowRight: [step, 0], ArrowUp: [0, -step], ArrowDown: [0, step] }[ev.key];
    if (k && st.mode === 'crop') { st.px = Math.max(-1, Math.min(1, st.px + k[0])); st.py = Math.max(-1, Math.min(1, st.py + k[1])); paint(); ev.preventDefault(); }
    else if (ev.key === '+' || ev.key === '=') { setZoom(st.zoom * 1.1); ev.preventDefault(); }
    else if (ev.key === '-') { setZoom(st.zoom / 1.1); ev.preventDefault(); }
  });

  const form = h('form', { method: 'dialog' },
    h('div', { class: 'dlg__head' }, h('h2', { id: 'icTitle' }, 'Icono del archivo')),
    h('div', { class: 'dlg__body' },
      h('div', { class: 'iconedit' },
        h('div', { class: 'iconedit__view' }, stage),
        h('div', { class: 'iconedit__side' },
          h('div', { class: 'row-actions' }, pick, reset), file,
          h('div', { class: 'seg', role: 'radiogroup', 'aria-label': 'Cómo encajar la imagen' },
            h('label', { for: 'icModeCrop', class: 'inline', style: 'cursor:pointer' }, mCrop, 'Recortar'),
            h('label', { for: 'icModeStretch', class: 'inline', style: 'cursor:pointer' }, mStretch, 'Estirar')),
          h('div', { class: 'field' }, h('label', { for: 'icZoom' }, 'Zoom'), zoom),
          h('div', { class: 'iconedit__smalls', 'aria-label': 'Así se verá' }, ...small),
          msg)),
      h('p', { class: 'hint' }, 'Se guarda como .ico (16 a 256 px) dentro del .checkpoint. Las zonas vacías quedan transparentes.')),
    h('div', { class: 'dlg__foot' },
      h('button', { class: 'btn btn--secondary', type: 'button', onclick: () => dlg.close('cancel') }, 'Cancelar'), ok));
  dlg.replaceChildren(form);
  paint();

  return new Promise(res => {
    let result = null;
    form.addEventListener('submit', ev => {
      ev.preventDefault();
      if (!img) return;
      const pngs = CK_SIZES.map(n => { const cv = document.createElement('canvas'); cv.width = cv.height = n; draw(cv.getContext('2d'), n); return cv.toDataURL('image/png'); });
      result = { pngs, preview: pngs[pngs.length - 1] };
      dlg.close('ok');
    });
    dlg.returnValue = '';
    dlg.onclose = () => res(result);
    dlg.showModal();
    pick.focus();
  });
}
