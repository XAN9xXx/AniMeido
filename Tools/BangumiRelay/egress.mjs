const callback = "https://auth.animeido.com/bangumi/callback";
const endpoint = "https://bgm.tv/oauth/access_token";
const route = "https://auth.animeido.com/_egress/bangumi/token";
const oauthErrors = new Set(["invalid_client","invalid_grant","invalid_request","unauthorized_client",
  "redirect_uri_mismatch","invalid_scope","access_denied"]);
const reply = (status, data = {}) => Response.json(data, {status, headers:{"Cache-Control":"no-store"}});

async function limitedText(message, max) {
  if (Number(message.headers.get("content-length")) > max) throw new Error("size");
  const reader = message.body?.getReader();
  if (!reader) return "";
  const decoder = new TextDecoder();
  let bytes = 0, text = "";
  try {
    for (;;) {
      const {value, done} = await reader.read();
      if (done) return text + decoder.decode();
      bytes += value.byteLength;
      if (bytes > max) { await reader.cancel(); throw new Error("size"); }
      text += decoder.decode(value, {stream:true});
    }
  } finally { reader.releaseLock(); }
}

export async function exchange(req, env, upstream) {
  const auth = req.headers.get("Authorization") || "";
  if (req.method !== "POST" || req.url !== route || !env.RELAY_IP ||
      req.headers.get("CF-Connecting-IP") !== env.RELAY_IP || !/^Bearer [a-f0-9]{64}$/.test(auth))
    return reply(404);
  const digest = new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(auth.slice(7))));
  if (Array.from(digest, b=>b.toString(16).padStart(2,"0")).join("") !== env.RELAY_KEY_SHA256) return reply(404);
  if (!env.BANGUMI_CLIENT_ID || !env.BANGUMI_CLIENT_SECRET) return reply(503,{error:"egress_unconfigured"});
  if (req.headers.get("content-type")?.split(";")[0] !== "application/x-www-form-urlencoded") return reply(415);

  let form;
  try { form = new URLSearchParams(await limitedText(req, 16384)); }
  catch { return reply(413); }
  const grant = form.get("grant_type");
  const names = grant === "authorization_code" ? ["grant_type","state","code"]
    : grant === "refresh_token" ? ["grant_type","refresh_token"] : [];
  if (!names.length || form.size !== names.length || names.some(k=>form.getAll(k).length !== 1 || !form.get(k)))
    return reply(400);
  form.set("client_id",env.BANGUMI_CLIENT_ID);
  form.set("client_secret",env.BANGUMI_CLIENT_SECRET);
  form.set("redirect_uri",callback);
  try {
    const res = await upstream(endpoint,{method:"POST",redirect:"manual",signal:AbortSignal.timeout(8000),
      headers:{Accept:"application/json","User-Agent":"AniMeido-Bangumi/0.1 (https://github.com/XAN9xXx/AniMeido)"},body:form});
    if (res.headers.get("content-type")?.split(";")[0] !== "application/json") return reply(502);
    const data = JSON.parse(await limitedText(res, 16384));
    if (!res.ok) {
      const error = oauthErrors.has(data?.error) ? data.error : "provider_rejected";
      return reply(error === "invalid_grant" ? 400 : 502,{error});
    }
    const {access_token,refresh_token,expires_in} = data;
    if (typeof access_token !== "string" || !access_token || typeof refresh_token !== "string" ||
        !refresh_token || !Number.isSafeInteger(expires_in) || expires_in <= 0) return reply(502);
    return reply(200,{access_token,refresh_token,expires_in});
  } catch { return reply(502); }
}

export default { fetch(req,env) { return exchange(req,env,fetch); } };
