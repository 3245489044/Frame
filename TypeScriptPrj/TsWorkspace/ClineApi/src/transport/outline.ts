/**
 * outline — 轻量结构大纲（Markdown 标题树 / TS·JS·C# 符号）+ glob 匹配工具。
 * 不依赖重型索引；供 read_outline、read_files summary、editor 写后回执共用。
 */

export interface OutlineEntry {
  line: number;
  level?: number;
  kind?: string;
  text: string;
}

export interface HeadingEntry {
  line: number;
  level: number;
  title: string;
}

const MARKDOWN_EXTENSIONS = new Set([".md", ".markdown", ".mdx"]);
const CODE_SYMBOL_RE = /^\s*(?:export\s+|declare\s+|public\s+|protected\s+|internal\s+|private\s+|static\s+|abstract\s+|sealed\s+|async\s+|override\s+|virtual\s+|readonly\s+|partial\s+)*(?:default\s+)?(function|class|interface|type|enum|struct|record|namespace|module|def|fn|func|export\s+const|export\s+let|const|let|var)\b/;
const CSHARP_METHOD_RE = /^\s*(?:public|protected|internal|private)\s+(?:static\s+|async\s+|virtual\s+|override\s+|sealed\s+|new\s+|partial\s+)*[\w<>\[\],?.]+\s+\w+\s*\([^;]*\)\s*(?:\{|=>)\s*$/;
const MD_HEADING_RE = /^(#{1,6})\s+(.+?)\s*#*\s*$/;

export function isMarkdownPath(filePath: string): boolean {
  const lower = filePath.toLowerCase();
  const dot = lower.lastIndexOf(".");
  return dot >= 0 && MARKDOWN_EXTENSIONS.has(lower.slice(dot));
}

export function extractHeadings(lines: string[]): HeadingEntry[] {
  const headings: HeadingEntry[] = [];
  for (let i = 0; i < lines.length; i++) {
    const match = MD_HEADING_RE.exec(lines[i]);
    if (!match) continue;
    headings.push({ line: i + 1, level: match[1].length, title: match[2].trim() });
  }
  return headings;
}

export function extractOutline(filePath: string, lines: string[], maxEntries = 120): OutlineEntry[] {
  if (isMarkdownPath(filePath)) {
    return extractHeadings(lines)
      .slice(0, maxEntries)
      .map((h) => ({ line: h.line, level: h.level, text: h.title }));
  }
  const lower = filePath.toLowerCase();
  const isCSharp = lower.endsWith(".cs");
  const entries: OutlineEntry[] = [];
  for (let i = 0; i < lines.length && entries.length < maxEntries; i++) {
    const line = lines[i];
    if (!line || line.length > 400) continue;
    if (isCSharp) {
      if (CSHARP_METHOD_RE.test(line)) {
        entries.push({ line: i + 1, kind: "method", text: line.trim().slice(0, 200) });
        continue;
      }
    }
    const symbol = CODE_SYMBOL_RE.exec(line);
    if (symbol) {
      const kind = symbol[1].replace(/^export\s+/, "");
      entries.push({ line: i + 1, kind, text: line.trim().slice(0, 200) });
    }
  }
  return entries;
}

/** Markdown 每段摘要：标题 + 首行预览（每条最多 3 个标题）。 */
export function extractMarkdownSections(lines: string[], maxEntries = 60): Array<{ line: number; level: number; title: string; preview: string }> {
  const headings = extractHeadings(lines).slice(0, maxEntries);
  const result: Array<{ line: number; level: number; title: string; preview: string }> = [];
  for (let i = 0; i < headings.length; i++) {
    const heading = headings[i];
    const from = heading.line;
    const nextLine = i + 1 < headings.length ? headings[i + 1].line - 1 : lines.length;
    let preview = "";
    for (let lineNo = from; lineNo < nextLine && lineNo <= from + 12; lineNo++) {
      const candidate = (lines[lineNo] ?? "").trim();
      if (!candidate || candidate === heading.title) continue;
      preview = candidate.slice(0, 120);
      break;
    }
    result.push({ line: heading.line, level: heading.level, title: heading.title, preview });
  }
  return result;
}

/** 将 glob（支持 **、*、?、{a,b}）转为正则；无 "/" 的模式默认匹配任意层级文件名。 */
export function globToRegExp(pattern: string): RegExp {
  let normalized = pattern.trim().replace(/\\/g, "/");
  while (normalized.startsWith("./")) normalized = normalized.slice(2);
  if (!normalized.includes("/")) normalized = `**/${normalized}`;
  let regex = "^";
  for (let i = 0; i < normalized.length; i++) {
    const ch = normalized[i];
    if (ch === "*") {
      if (normalized[i + 1] === "*") {
        i++;
        if (normalized[i + 1] === "/") {
          i++;
          regex += "(?:.*/)?";
        } else {
          regex += ".*";
        }
      } else {
        regex += "[^/]*";
      }
    } else if (ch === "?") {
      regex += "[^/]";
    } else if (ch === "{") {
      const close = normalized.indexOf("}", i);
      if (close > i) {
        const options = normalized.slice(i + 1, close).split(",").map((part) => part.replace(/[.*+?^${}()|[\]\\]/g, "\\$&"));
        regex += `(?:${options.join("|")})`;
        i = close;
      } else {
        regex += "\\{";
      }
    } else if (".+^$()|[]\\".includes(ch)) {
      regex += `\\${ch}`;
    } else {
      regex += ch;
    }
  }
  regex += "$";
  return new RegExp(regex, process.platform === "win32" ? "i" : "");
}

export function matchesGlob(relPath: string, pattern: string): boolean {
  const normalized = relPath.replace(/\\/g, "/");
  return globToRegExp(pattern).test(normalized);
}
