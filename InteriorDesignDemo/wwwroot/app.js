'use strict';
const $ = id => document.getElementById(id);
const roomInput = $('room'), refInput = $('reference'), category = $('category');
let roomFile = null, refFile = null, region = null, start = null, busy = false, ready = false, outputUrl = null;
let roomUrl = null, refUrl = null;

function status(message, error = false) {
  $('status').textContent = message;
  $('status').classList.toggle('error', error);
}
function refresh() {
  $('combine').disabled = !ready || busy || !roomFile || !refFile || !region || !category.value;
  $('combine').firstChild.textContent = busy ? 'Combining… ' : 'Combine photos ';
}
function invalidate() {
  if (outputUrl) URL.revokeObjectURL(outputUrl);
  outputUrl = null;
  $('output').removeAttribute('src');
  $('download').removeAttribute('href');
  $('result').hidden = true;
}
function selection() {
  const el = $('selection');
  el.hidden = !region;
  if (region) {
    el.style.left = (region.x*100)+'%';
    el.style.top = (region.y*100)+'%';
    el.style.width = (region.w*100)+'%';
    el.style.height = (region.h*100)+'%';
  }
  refresh();
}
function upload(file, kind) {
  if (busy) return;
  if (!file) return;
  if (!['image/jpeg','image/png'].includes(file.type) || file.size > 8*1024*1024) {
    status('Please choose a JPG or PNG image under 8 MB.', true); return;
  }
  invalidate();
  if (kind === 'room') {
    if (roomUrl) URL.revokeObjectURL(roomUrl);
    roomFile = file; region = null; start = null;
    roomUrl = URL.createObjectURL(file); $('roomImage').src = roomUrl;
    $('roomEmpty').hidden = true; $('roomLoaded').hidden = false;
    selection();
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
  roomFile = null; region = null; $('roomLoaded').hidden = true; $('roomEmpty').hidden = false;
  selection(); status('The room image could not be opened.', true);
});
$('refImage').addEventListener('error', () => {
  refFile = null; $('refLoaded').hidden = true; $('refEmpty').hidden = false;
  refresh(); status('The reference image could not be opened.', true);
});
const stage = $('roomStage');
function point(event) {
  const r = stage.getBoundingClientRect();
  return {x:Math.max(0,Math.min(1,(event.clientX-r.left)/r.width)),y:Math.max(0,Math.min(1,(event.clientY-r.top)/r.height))};
}
stage.addEventListener('pointerdown', event => {
  if (!roomFile || busy || event.button !== 0) return;
  event.preventDefault(); stage.setPointerCapture(event.pointerId); invalidate();
  start = point(event); region = {x:start.x,y:start.y,w:0,h:0}; selection();
});
stage.addEventListener('pointermove', event => {
  if (!start) return;
  const p = point(event);
  region = {x:Math.min(start.x,p.x), y:Math.min(start.y,p.y), w:Math.abs(p.x-start.x),h:Math.abs(p.y-start.y)};
  selection();
});
function finish() {
  start = null;
  if (region && (region.w < .015 || region.h < .015)) region = null;
  selection();
}
stage.addEventListener('pointerup', finish);
stage.addEventListener('pointercancel', finish);
$('clearRegion').addEventListener('click', () => { if (!busy) {region = null; start = null; selection(); invalidate();} });
category.addEventListener('change', () => {invalidate(); refresh();});
async function config() {
  try {
    const response = await fetch('/api/config');
    if (!response.ok) throw Error();
    const c = await response.json();
    for (const item of c.categories) category.add(new Option(item.label,item.id));
    category.disabled = false;
    if(c.ocr === 'enabled'){
      $('ocrDot').classList.add('good');
      $('securityTitle').textContent = 'Local text screening enabled';
      $('securityText').textContent = 'Images with detected letters or numbers are rejected. Only predefined edits are allowed.';
    } else if(c.ocr === 'required-unavailable'){
      $('ocrDot').classList.add('bad');
      $('securityTitle').textContent = 'Text screening required but unavailable';
      $('securityText').textContent = 'Install and configure Tesseract before combining.';
      return;
    } else {
      $('securityTitle').textContent = 'Offline preview · OCR not installed';
      $('securityText').textContent = 'No AI will read or follow image instructions. Install Tesseract to test text blocking.';
    }
    ready = true; refresh();
  } catch { status('Cannot connect to the C# demo server.', true); }
}
$('combine').addEventListener('click', async () => {
  if (!ready || busy || !roomFile || !refFile || !region || !category.value) return;
  busy = true; roomInput.disabled = refInput.disabled = category.disabled = true; refresh(); invalidate();
  status('Checking uploads and creating your preview…');
  const form = new FormData();
  form.append('room', roomFile); form.append('reference', refFile); form.append('category', category.value);
  for (const [k,v] of Object.entries(region)) form.append(k, String(v));
  try {
    const response = await fetch('/api/combine', {method:'POST', headers:{'X-Interior-Demo':'1'}, body:form});
    if (!response.ok) {
      let msg = 'Request rejected ('+response.status+').';
      try { msg = (await response.json()).error || msg; } catch {}
      throw new Error(msg);
    }
    const blob = await response.blob();
    if (blob.type !== 'image/png') throw Error('The server did not return an image.');
    outputUrl = URL.createObjectURL(blob);
    $('output').src = outputUrl; $('download').href = outputUrl; $('result').hidden = false;
    status('Preview ready. Only the marked region was modified.');
    $('result').scrollIntoView({behavior:'smooth', block:'nearest'});
  } catch (e) { status(e.message || 'Preview failed.', true); }
  finally {busy = false; roomInput.disabled = refInput.disabled = category.disabled = false; refresh();}
});
config();
