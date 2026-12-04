// أدوات مشتركة لواجهة مفتاح وبوابة الأدمن: الطلبات، تهريب النص، الأرقام (لاتينية كما في منصة مفتاح)، التنبيهات
export const $ = (s, r = document) => r.querySelector(s);
export const $$ = (s, r = document) => [...r.querySelectorAll(s)];
export const esc = v => String(v ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]);
export const num = (v, d = 2) => Number(v ?? 0).toLocaleString('en-US', { maximumFractionDigits: d, minimumFractionDigits: 0 });
export const sar = v => Number(v ?? 0).toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
export const when = t => t ? new Date(t).toLocaleString('ar-SA-u-nu-latn-ca-gregory', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'Asia/Riyadh' }) : '—';
export const day = t => t ? new Date(t).toLocaleDateString('ar-SA-u-nu-latn-ca-gregory', { dateStyle: 'medium', timeZone: 'Asia/Riyadh' }) : '—';
export class ApiError extends Error { constructor(status, code, message) { super(message); this.status = status; this.code = code; } }
let bearer = null;
export const setToken = t => { bearer = t; };
export async function api(method, url, body, opts = {}) {
  const init = { method, headers: { 'X-Miftah': '1' }, credentials: 'same-origin' };
  if (bearer) init.headers.Authorization = 'Bearer ' + bearer;
  if (body instanceof FormData) init.body = body;
  else if (body !== undefined) { init.headers['Content-Type'] = 'application/json'; init.body = JSON.stringify(body); }
  let res;
  try { res = await fetch(url, init); } catch { throw new ApiError(0, 'network', 'تعذر الاتصال. تحقق من الإنترنت وحاول مرة ثانية.'); }
  if (opts.blob && res.ok) return res;
  const text = await res.text();
  const data = text ? (() => { try { return JSON.parse(text); } catch { return text; } })() : null;
  if (!res.ok) { const e = data?.error || {}; throw new ApiError(res.status, e.code || res.status, e.message || (res.status === 429 ? 'طلبات كثيرة، انتظر دقيقة.' : 'صار خطأ غير متوقع، حاول مرة ثانية')); }
  return data;
}
let tt;
export function toast(msg, err = false) { const t = $('#toast'); if (!t) return; t.textContent = msg; t.className = err ? 'err' : ''; t.style.display = 'block'; clearTimeout(tt); tt = setTimeout(() => t.style.display = 'none', 5000); }
export async function busy(btn, fn) {
  if (btn) btn.disabled = true;
  try { return await fn(); } catch (e) { toast(e.message, true); throw e; } finally { if (btn) btn.disabled = false; }
}
export const opts = (m, sel) => Object.entries(m).map(([k, v]) => `<option value="${esc(k)}" ${k === sel ? 'selected' : ''}>${esc(v)}</option>`).join('');
