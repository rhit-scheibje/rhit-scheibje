'use strict';
const $ = id => document.getElementById(id);
const roomInput = $('room'), refInput = $('reference'), category = $('category');
let roomFile = null, refFile = null, busy = false, ready = false, outputUrl = null;
let roomUrl = null, refUrl = null;

function status(message, error = false) {
  $('status').textContent = message;
  $('status').classList.toggle('error', error);
}
function refresh() {
  $('combine').disabled = !ready || busy || !roomFile || !refFile || !category.value;
  $('combine').firstChild.textContent = busy ? 'Generating… ' : 'Combine photos ';
}
function invalidate() {
  if (outputUrl) URL.revokeObjectURL(outputUrl);
  outputUrl = null;
  $('output').removeAttribute('src');
  $('download').removeAttribute('href');
  $('result').hidden = true;
}
function upload(file, kind) {
  if (busy || !file) return;
  if (!['image/jpeg','image/png'].includes(file.type) || file.size > 8*1024*1024) {
    status('Please choose a JPG or PNG image under 8 MB.', true); return;
  }
  invalidate();
  if (kind === 'room') {
    if (roomUrl) URL.revokeObjectURL(roomUrl);
    roomFile = file;
    roomUrl = URL.createObjectURL(file); $('roomImage').src = roomUrl;
    $('roomEmpty').hidden = true; $('roomLoaded').hidden = false;
  } else {
    if (refUrl) URL.revokeObjectURL(refUrl);
    refFile = file;
    refUrl = URL.createObjectURL(file); $('refImage').src = refUrl;
    $('refEmpty').hidden = true; $('refLoaded').hidden = false;
  }
  status(''); refresh();
}
roomInput.addEventListener('change', () => upload(roomInput.files[0], 'room'));
refInput.addEventListener('change', () => upload(refInput.files[0], 'ref'));
$('roomImage').addEventListener('error', () => {
  roomFile = null; $('roomLoaded').hidden = true; $('roomEmpty').hidden = false;
  refresh(); status('The room image could not be opened.', true);
});
$('refImage').addEventListener('error', () => {
  refFile = null; $('refLoaded').hidden = true; $('refEmpty').hidden = false;
  refresh(); status('The reference image could not be opened.', true);
});
category.addEventListener('change', () => {invalidate(); refresh();});

async function config() {
  try {
    const response = await fetch('/api/config');
    if (!response.ok) throw Error();
    const c = await response.json();
    for (const item of c.categories) category.add(new Option(item.label,item.id));
    category.disabled = false;
    if (c.ocr === 'enabled' && c.modelReady) {
      $('ocrDot').classList.add('good');
      $('securityTitle').textContent = 'Local AI ready · text screening enabled';
      $('securityText').textContent = 'Detected text is rejected. Only predefined interior edits are accepted.';
    } else {
      $('ocrDot').classList.add('bad');
      $('securityTitle').textContent = 'Setup required before generation';
      const needs = [];
      if (!c.modelReady) needs.push('Local FLUX or segmentation setup missing: see setup-model.ps1, setup-segmentation.ps1 and README.');
      if (c.ocr !== 'enabled') needs.push('Install Tesseract OCR and configure TESSERACT_PATH.');
      $('securityText').textContent = needs.join(' ');
    }
    // Enable submission after inputs are complete; the API provides actionable setup errors.
    ready = true; refresh();
  } catch { status('Cannot connect to the C# demo server.', true); }
}

$('combine').addEventListener('click', async () => {
  if (!ready || busy || !roomFile || !refFile || !category.value) return;
  busy = true; roomInput.disabled = refInput.disabled = category.disabled = true; refresh(); invalidate();
  status('Screening images, identifying the target, and applying the smallest localized edit. This may take several minutes.');
  const form = new FormData();
  form.append('room', roomFile); form.append('reference', refFile); form.append('category', category.value);
  try {
    const response = await fetch('/api/combine', {method:'POST',headers:{'X-Interior-Demo':'1'},body:form});
    if (!response.ok) {
      let msg = 'Request rejected ('+response.status+').';
      try {msg=(await response.json()).error||msg;} catch {}
      throw new Error(msg);
    }
    const blob = await response.blob();
    if (blob.type !== 'image/png') throw Error('The server did not return an image.');
    outputUrl = URL.createObjectURL(blob);
    $('output').src = outputUrl; $('download').href = outputUrl; $('result').hidden = false;
    status('Localized edit ready. Pixels outside the detected region were preserved. Review the target for accuracy.');
    $('result').scrollIntoView({behavior:'smooth',block:'nearest'});
  } catch(e) {status(e.message || 'Generation failed.',true);}
  finally {busy=false; roomInput.disabled=refInput.disabled=category.disabled=false; refresh();}
});
config();
