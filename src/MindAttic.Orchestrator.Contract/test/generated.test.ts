// M.ORCH-T3719: the generated C# and JSON Schema match contract.ts. Changing contract.ts without `npm run build` fails it.
// Run only when the owner asks: npm test, in this package.
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { test } from 'node:test';

const root = fileURLToPath(new URL('..', import.meta.url));
const generator = join(root, 'node_modules/@mindattic/electron-bridge/bin/mindattic-contract.mjs');
const checkedIn = {
  'Orchestrator.Contract.g.cs': join(root, '../MindAttic.Orchestrator.Core/Ui/Contract'),
  'contract.schema.json': join(root, '../MindAttic.Orchestrator.Core/Ui/Contract'),
  'Orchestrator.Methods.g.cs': join(root, '../MindAttic.Orchestrator.UiHost/Contract'),
};

void test('the generated files are up to date with contract.ts', () => {
  const out = mkdtempSync(join(tmpdir(), 'orchestrator-contract-'));
  try {
    execFileSync(process.execPath, [generator, join(root, 'src/contract.ts'), '--out', out], { stdio: 'pipe' });
    for (const [file, dir] of Object.entries(checkedIn)) {
      assert.equal(
        readFileSync(join(dir, file), 'utf8'),
        readFileSync(join(out, file), 'utf8'),
        `${file} is stale: run npm run build in src/MindAttic.Orchestrator.Contract and commit the result.`,
      );
    }
  } finally {
    rmSync(out, { recursive: true, force: true });
  }
});
