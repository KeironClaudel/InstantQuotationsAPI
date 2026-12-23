// The HTTP caller never supplies a Storage key, an object ID, or an action.
export async function runBatch(ticket, store, remove) {
  if (!/^[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}$/.test(ticket)) return 403;
  const run = await store.consume(ticket);
  if (!run) return 403;
  let processed = 0;
  if (!run.dry_run) {
    for (let i = 0; i < 10; i++) {
      const item = await store.claim();
      if (!item) break;
      if (!/^([a-f0-9]{32}\/){3}[a-f0-9]{32}\.(jpg|png)$/.test(item.object_path)) {
        await store.record(item.id, "invalid_path");
        continue;
      }
      let result;
      try {
        result = await remove(item.object_path) ? "accepted" : "rejected";
      } catch {
        result = "unavailable";
      }
      await store.record(item.id, result);
      processed++;
      if (result === "unavailable") break;
    }
  }
  await store.finish(run.id, processed);
  return 200;
}
