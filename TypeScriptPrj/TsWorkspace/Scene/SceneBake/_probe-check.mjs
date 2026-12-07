import { join } from 'node:path';
import { runPlan } from './build/actions/plan.js';
import { runBake } from './build/actions/bake.js';
import { runPreview } from './build/actions/preview.js';
import { runCheck } from './build/actions/check.js';

const recipePath = join(process.cwd(), 'fixtures/recipes/smoke_crate_stack.json');
const outDir = join(process.cwd(), 'out/_probe-check');

const planned = runPlan({ recipePath, outDir });
const baked = runBake({ recipePath, outDir, planSlice: planned.data.planSlice });
const preview = runPreview({ glbPath: String(baked.data.glbPath), outDir });
const checked = runCheck({
  planSlice: planned.data.planSlice,
  glbPath: String(baked.data.glbPath),
  outDir,
  recipePath,
  previewDir: outDir,
  previewSlice: preview.data.previewSlice,
});
console.log(JSON.stringify({ status: checked.status, data: checked.data, errors: checked.errors, warnings: checked.warnings }, null, 2).slice(0, 4000));
