import test from "node:test";
import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { exchange } from "./egress.mjs";

const key="a".repeat(64), address="192.0.2.1";
const env={ RELAY_KEY_SHA256:createHash("sha256").update(key).digest("hex"),RELAY_IP:address,BANGUMI_CLIENT_ID:"example", BANGUMI_CLIENT_SECRET:"not-real" };
const url="https://auth.animeido.com/_egress/bangumi/token";
function req(fields, token=key, ip=address) {
  return new Request(url,{method:"POST",headers:{"cf-connecting-ip":ip,Authorization:"Bearer "+token},body:new URLSearchParams(fields)});
}
test("Gates calls before contacting provider; rejects unconfigured or overridden fields",async()=>{
  const fields={grant_type:"refresh_token",refresh_token:"fake"};
  const no=()=>assert.fail("no upstream request allowed");
  for(const r of [req(fields,"bad"),req(fields,key,"192.0.2.2")])
    assert.equal((await exchange(r,env,no)).status,404);
  assert.equal((await exchange(req(fields),{...env,BANGUMI_CLIENT_SECRET:""},no)).status,503);
  assert.equal((await exchange(req({...fields,client_secret:"override"}),env,no)).status,400);
});
test("Only fixed grants reach Bangumi; credentials, headers and response fields stay scoped",async()=>{
  for (const fields of [{grant_type:"authorization_code",state:"test",code:"abc"},{grant_type:"refresh_token",refresh_token:"fake"}]) {
    const r=await exchange(req(fields),env,async (url,init)=>{
      assert.equal(url,"https://bgm.tv/oauth/access_token");assert.equal(init.redirect,"manual");
      assert.equal(new Headers(init.headers).get("Authorization"),null);
      assert.equal(init.body.get("client_secret"),env.BANGUMI_CLIENT_SECRET);
      assert.equal(init.body.get("redirect_uri"),"https://auth.animeido.com/bangumi/callback");
      for (const [k,v] of Object.entries(fields)) assert.equal(init.body.get(k),v);
      return Response.json({access_token:"fake-a",refresh_token:"fake-r",expires_in:3600,extra:"private"});
    });
    assert.equal(r.status,200);assert.equal(r.headers.get("Cache-Control"),"no-store");
    assert.deepEqual(await r.json(),{access_token:"fake-a",refresh_token:"fake-r",expires_in:3600});
  }
});
test("Upstream errors never echo descriptions, redirects or secrets",async()=>{
  const fields={grant_type:"refresh_token",refresh_token:"fake"};
  const r=await exchange(req(fields),env,async()=>Response.json({error:"invalid_grant",error_description:"private"},{status:400}));
  assert.equal(r.status,400);assert.deepEqual(await r.json(),{error:"invalid_grant"});
  const bad=await exchange(req(fields),env,async()=>Response.redirect("https://example.invalid/",307));
  assert.equal(bad.status,502);assert.equal(bad.headers.get("Location"),null);
});
