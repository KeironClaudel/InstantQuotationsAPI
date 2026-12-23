import test from "node:test";
import assert from "node:assert/strict";
import { runBatch } from "../functions/attachment-retries/worker.mjs";

const ticket = "b71a84d3-0308-48af-afa9-7ab38eafa005";
const path = ("a".repeat(32) + "/").repeat(3) + "a".repeat(32) + ".png";
test("reject unknown triggers and respect database dry runs", async () => {
  assert.equal(await runBatch("x", {}, null), 403);
  assert.equal(await runBatch(ticket, { consume: () => null }, null), 403);
  assert.equal(await runBatch(ticket, { consume: () => ({dry_run:true}), finish: (_, n) => assert.equal(n, 0) }, null), 200);
});
test("refuse non-attachment paths and bound the retry batch", async () => {
  let index = 0;
  let removed = 0;
  const results = [];
  const store = {
    consume: () => ({}),
    claim: () => ({id: index, object_path: index++ ? path : "logos/file.jpg"}),
    record: (_, r) => results.push(r),
    finish: (_, count) => assert.equal(count, 9),
  };
  await runBatch(ticket, store, key => { assert.equal(key,path); removed++; return true; });
  assert.equal(results[0], "invalid_path");
  assert.equal(removed, 9);
});
test("stop on a transport failure and record the failure", async () => {
  const store = {
    consume: () => ({}), claim: () => ({id:1, object_path:path}),
    record: (_, result) => assert.equal(result, "unavailable"),
    finish: (_, count) => assert.equal(count, 1),
  };
  await runBatch(ticket, store, () => { throw new Error(); });
});
