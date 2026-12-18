// Checks that the screens in src/ take their look from the parts of @eolent/ui only, as the kit's own screens must:
//   - no className, class or style attribute (a part or a prop of one instead);
//   - no import of Tailwind, tailwind-merge or class-variance-authority;
//   - no plain description list or table (dl, dt, dd, table, thead, tbody, tfoot, tr, th, td): the kit does not style plain elements, so a record
//     shown with them stacks every label and value in one column. Use DetailList and Detail, RecordFields or RecordSection, or DataGrid and the Table parts.
// Run by `npm test`. It fails on the first screen that breaks a rule and lists them all. With --report it lists them and passes: `eolent-web upgrade` sets
// it when an application still has such screens, until they are moved (the `update-screens` skill of the eolent plugin removes the flag after the last one).
// Tests (*.test.ts, *.test.tsx) and src/generated are not checked.
import { readdirSync, readFileSync } from "node:fs";
import { join, relative } from "node:path";
import { fileURLToPath } from "node:url";

const root = fileURLToPath(new URL("..", import.meta.url));
const src = join(root, "src");
const report = process.argv.includes("--report");

function sources(folder) {
  return readdirSync(folder, { recursive: true, encoding: "utf8" })
    .filter((name) => /\.tsx?$/.test(name) && !/\.test\.tsx?$/.test(name) && !/^generated[\\/]/.test(name))
    .map((name) => join(folder, name));
}

function problemsOf(source) {
  const problems = [];
  for (const match of source.matchAll(/(?<![\w$.-])(className|class|style)=[{"']/g)) {
    problems.push(`a ${match[1]} attribute`);
  }
  for (const match of source.matchAll(
    /(?:from|import)\s+["'](tailwindcss|tailwind-merge|class-variance-authority)(?:\/[^"']*)?["']/g,
  )) {
    problems.push(`an import of ${match[1]}`);
  }
  for (const match of source.matchAll(/<(dl|dt|dd|table|thead|tbody|tfoot|tr|th|td)(?=[\s>/])/g)) {
    problems.push(`a plain <${match[1]}>`);
  }
  return problems;
}

const found = [];
for (const file of sources(src)) {
  for (const problem of problemsOf(readFileSync(file, "utf8"))) {
    found.push(`${relative(root, file).replaceAll("\\", "/")}: ${problem}`);
  }
}

if (found.length > 0) {
  console.log(found.join("\n"));
  if (report) {
    console.log(`check-screens: ${String(found.length)} to move to the parts of @eolent/ui (reported, not failed: --report).`);
  } else {
    console.error(
      "check-screens: screens take their look from the parts of @eolent/ui. Use DetailList and Detail, RecordFields or RecordSection for a record, DataGrid or the Table parts for a table, and a part or a prop of one instead of a class or a style.",
    );
    process.exitCode = 1;
  }
}
