import { describe, it } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import vm from "node:vm";
import { createRequire } from "node:module";
import { useI18nStore, extractDefaultValue } from "./i18nStore";

void describe("i18nStore", () => {
  void it("extractDefaultValue should extract default from string parameter", () => {
    const res1 = extractDefaultValue("Default Text");
    assert.equal(res1.fallbackDefault, "Default Text");
    assert.equal(res1.interpolationParams, undefined);

    const res2 = extractDefaultValue("Default Text", { foo: "bar" });
    assert.equal(res2.fallbackDefault, "Default Text");
    assert.deepEqual(res2.interpolationParams, { foo: "bar" });
  });

  void it("extractDefaultValue should extract defaultValue property from object", () => {
    const res = extractDefaultValue({ defaultValue: "Custom Default", count: 5 });
    assert.equal(res.fallbackDefault, "Custom Default");
    assert.deepEqual(res.interpolationParams, { count: 5 });
  });

  void it("extractDefaultValue should return fallback when defaultValue is string", () => {
    const res = extractDefaultValue(undefined, "String Fallback");
    assert.equal(res.fallbackDefault, "String Fallback");
    assert.equal(res.interpolationParams, undefined);
  });

  void it("t should translate key or return fallback default value", () => {
    const store = useI18nStore.getState();
    store.setLocale("en");

    // Known ground truth key
    const val = store.t("common.save", undefined, "Save");
    assert.equal(typeof val, "string");

    // Unknown key with fallback
    const missingKey1 = `test.${"missing"}`;
    const fallback = store.t(missingKey1, undefined, "Fallback Message");
    assert.equal(fallback, "Fallback Message");

    // Unknown key without fallback returns key
    const missingKey2 = `test.${"missing.two"}`;
    const missing = store.t(missingKey2);
    assert.equal(missing, missingKey2);
  });

  void it("t should interpolate variables correctly", () => {
    const store = useI18nStore.getState();
    store.setLocale("en");

    const objKey = `test.${"interpolate.obj"}`;
    const textWithObj = store.t(objKey, { name: "Seedarr" }, "Hello {name}");
    assert.equal(textWithObj, "Hello Seedarr");

    const arrKey = `test.${"interpolate.arr"}`;
    const textWithArray = store.t(arrKey, ["Alice", "Bob"], "Users: {0} and {1}");
    assert.equal(textWithArray, "Users: Alice and Bob");
  });

  void it("setLocale should ignore unsupported locales", () => {
    const store = useI18nStore.getState();
    store.setLocale("en");
    // @ts-expect-error testing invalid locale
    store.setLocale("invalid-xyz");
    assert.equal(useI18nStore.getState().locale, "en");
  });
});

void describe("sync-i18n locale synchronization", () => {
  void it("writes each locale with its declared variable name and preserves translations", () => {
    const scriptPath = path.resolve(import.meta.dirname, "../../scripts/sync-i18n.js");
    const previousDirectory = process.cwd();
    let script: string;
    try {
      process.chdir(path.dirname(scriptPath));
      script = fs.readFileSync("./sync-i18n.js", "utf8");
    } finally {
      process.chdir(previousDirectory);
    }
    const locales = path.resolve(path.dirname(scriptPath), "../src/i18n/locales");
    const files = new Map<string, string>();
    files.set(
      path.join(locales, "en.ts"),
      'const en = { common: { save: "Save", cancel: "Cancel" } }; export default en;',
    );
    files.set(
      path.join(locales, "de.ts"),
      'const de = { common: { save: "Speichern" } }; export default de;',
    );
    const written: string[] = [];
    const fakeFs = {
      existsSync: (name: string) => files.has(name),
      readFileSync: (name: string) => {
        const content = files.get(name);
        if (content === undefined) throw new Error("Missing test file: " + name);
        return content;
      },
      writeFileSync: (name: string, content: string) => {
        files.set(name, content);
        written.push(path.basename(name));
      },
    };
    const requireModule = createRequire(import.meta.url);
    vm.runInNewContext(script, {
      __dirname: path.dirname(scriptPath),
      require: (name: string) => (name === "fs" ? fakeFs : requireModule(name)),
      console: { log: () => {} },
    });

    const expected = new Map([
      ["en", "en"], ["zh-CN", "zhCN"], ["es", "es"], ["de", "de"],
      ["fr", "fr"], ["pt", "pt"], ["ru", "ru"], ["it", "it"],
      ["ja", "ja"], ["ko", "ko"], ["hi", "hi"], ["ar", "ar"],
      ["id", "id"], ["tr", "tr"], ["vi", "vi"], ["bn", "bn"],
      ["mr", "mr"], ["te", "te"], ["ta", "ta"], ["ur", "ur"],
    ]);
    assert.deepEqual(written, [...expected.keys()].map((locale) => locale + ".ts"));
    for (const [locale, variable] of expected) {
      const content = files.get(path.join(locales, locale + ".ts")) ?? "";
      assert.equal(content.startsWith("const " + variable + " = "), true, locale);
      assert.equal(content.endsWith("export default " + variable + ";" + String.fromCharCode(10)), true, locale);
      assert.equal(content.includes('cancel: "Cancel"'), true, locale);
    }
    assert.equal((files.get(path.join(locales, "de.ts")) ?? "").includes('save: "Speichern"'), true);
  });
});
