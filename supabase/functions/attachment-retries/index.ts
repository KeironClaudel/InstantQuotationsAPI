import postgres from "npm:postgres@3.4.7";
import { runBatch } from "./worker.mjs";

const sql = postgres(Deno.env.get("SUPABASE_DB_URL")!, {
  max: 1, prepare: false, idle_timeout: 5, connect_timeout: 8,
});
const store = {
  async consume(ticket: string) {
    const [run] = await sql`update attachment_ops.runs set ticket=null, started_at=now()
      where ticket=${ticket}::uuid and started_at is null and scheduled_at > now()-interval '3 minutes'
      returning id,dry_run`;
    if (run) await verifyBucket();
    return run;
  },
  async claim() {
    const [item] = await sql`select * from attachment_ops.claim_next()`;
    return item;
  },
  async record(id: string, result: string) {
    // HTTP success alone does not prove removal. Verify absence in the catalog.
    await sql`update attachment_ops.cases c set
      closed_at=case when not exists (select from attachment_ops.inventory i
          where i.object_id=c.object_id and i.object_path=c.object_path and i.object_version=c.object_version)
        then now() end, last_result=${result}
      where c.id=${id}::uuid`;
  },
  async finish(id: string, processed: number) {
    await sql`update attachment_ops.runs set finished_at=now(), processed=${processed} where id=${id}::uuid`;
  },
};

function storageConnection() {
  const url = Deno.env.get("SUPABASE_URL")!;
  const key = JSON.parse(Deno.env.get("SUPABASE_SECRET_KEYS") ?? "{}").default ??
    Deno.env.get("SUPABASE_SERVICE_ROLE_KEY");
  if (!key) throw new Error("Missing Storage credentials");
  const headers = new Headers({ apikey: key, "Content-Type": "application/json" });
  if (!key.startsWith("sb_secret_")) headers.set("Authorization", "Bearer " + key);
  return { url, headers };
}

async function verifyBucket() {
  const { url, headers } = storageConnection();
  const response = await fetch(url + "/storage/v1/bucket/quotation-attachments", {
    headers, signal: AbortSignal.timeout(6500), redirect: "error",
  });
  if (!response.ok) throw new Error("Storage unavailable");
  const bucket = await response.json();
  if (bucket.id !== "quotation-attachments" || bucket.public !== false)
    throw new Error("Private bucket required");
}

async function remove(path: string) {
  const { url, headers } = storageConnection();
  const response = await fetch(url + "/storage/v1/object/quotation-attachments", {
    method: "DELETE", headers, body: JSON.stringify({ prefixes: [path] }),
    signal: AbortSignal.timeout(6500), redirect: "error",
  });
  await response.body?.cancel();
  return response.ok;
}

Deno.serve(async request => {
  if (request.method !== "POST") return new Response(null, { status: 405 });
  try {
    const status = await runBatch(request.headers.get("x-job-ticket") ?? "", store, remove);
    return new Response(null, { status });
  } catch {
    console.error("Attachment job interrupted. Pending files will be rechecked.");
    return new Response(null, { status: 503 });
  }
});
