// SPDX-License-Identifier: MPL-2.0
// Copyright Aquavelle contributors.
import { LanguageTags, UnicodeTextLimits, createTextRuntime } from "../localization/localization-runtime.mjs";

export const PROJECT_SNAPSHOT_FORMAT = "org.innvt.aquavelle/connected-project-snapshot";
export const PROJECT_SNAPSHOT_SCHEMA_VERSION = 1;
export const MAXIMUM_PROJECT_SNAPSHOT_UTF8_BYTES = 2 * 1024 * 1024;
export const MAXIMUM_PROJECT_SNAPSHOT_TASKS = 100;
export const MAXIMUM_PROJECT_SNAPSHOT_OBSERVATIONS = 100;
export const MAXIMUM_PROJECT_SNAPSHOT_MEDIA = 20;
export const MAXIMUM_MEDIA_SIZE_BYTES = 20 * 1024 * 1024;
export const ALLOWED_MEDIA_CONTENT_TYPES = Object.freeze(["image/png", "image/jpeg", "image/webp", "video/mp4"]);

const INVALID_SNAPSHOT_MESSAGE = "The selected bytes are not a supported complete schema1 project snapshot.";
const INT64_MAX = 9223372036854775807n;
const ZERO_GUID = "00000000-0000-0000-0000-000000000000";
const GUID_D_PATTERN = /^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$/;
const POSITIVE_INTEGER_TOKEN_PATTERN = /^[1-9][0-9]*$/;
const UTC_INSTANT_PATTERN = /^(?!0000)(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2}):(\d{2})(?:\.(\d{1,7}))?(?:Z|[+-]00:00)$/;

const ROOT_KEYS = ["format", "schemaVersion", "accountId", "ownerProfileId", "projectId", "revision",
  "updatedAtUtc", "capturedAtUtc", "project", "coverage"];
const PROJECT_KEYS = ["name", "description", "notes", "plan", "language", "tasks", "observations", "media"];
const TASK_REQUIRED_KEYS = ["id", "title", "completed"];
const TASK_OPTIONAL_KEYS = ["expectedRevision"];
const OBSERVATION_REQUIRED_KEYS = ["id", "subject", "unit", "notes", "observedAtUtc"];
const OBSERVATION_OPTIONAL_KEYS = ["value"];
const MEDIA_KEYS = ["id", "revision", "contentRevision", "fileName", "contentType", "sizeBytes", "status"];
const COVERAGE_SUPPORTED_KEYS = new Set([
  "savedProjectIncluded",
  "tasksIncluded",
  "manualObservationsIncluded",
  "attachmentMetadataIncluded",
]);
const COVERAGE_KEYS = [
  "savedProjectIncluded",
  "tasksIncluded",
  "manualObservationsIncluded",
  "attachmentMetadataIncluded",
  "attachmentBytesIncluded",
  "unsavedDraftsIncluded",
  "publicationsIncluded",
  "conversationAndAccountHistoryIncluded",
];
const ALLOWED_MEDIA_TYPE_SET = new Set(ALLOWED_MEDIA_CONTENT_TYPES);

export class ProjectSnapshotError extends Error {
  constructor(message = INVALID_SNAPSHOT_MESSAGE) {
    super(message);
    this.name = "ProjectSnapshotError";
  }
}

function invalid() {
  return new ProjectSnapshotError(INVALID_SNAPSHOT_MESSAGE);
}

function strictScalarText(text) {
  for (let index = 0; index < text.length; index++) {
    const code = text.charCodeAt(index);
    if (code >= 0xd800 && code <= 0xdbff) {
      const low = text.charCodeAt(++index);
      if (!(low >= 0xdc00 && low <= 0xdfff)) return false;
    } else if (code >= 0xdc00 && code <= 0xdfff) {
      return false;
    }
  }
  return true;
}

/** Formats a finite IEEE-754 binary64 exactly like .NET Utf8JsonWriter.WriteNumberValue(double). */
export function formatProducerDouble(value) {
  if (typeof value !== "number" || !Number.isFinite(value)) return null;
  if (Object.is(value, -0)) return "-0";
  if (value === 0) return "0";
  const negative = value < 0;
  const serialized = String(negative ? -value : value);
  let digits;
  let exponent;
  const eIndex = serialized.indexOf("e");
  if (eIndex !== -1) {
    digits = serialized.slice(0, eIndex).replace(".", "");
    exponent = Number(serialized.slice(eIndex + 1));
  } else {
    const dotIndex = serialized.indexOf(".");
    if (dotIndex !== -1) {
      const integerPart = serialized.slice(0, dotIndex);
      const fractionPart = serialized.slice(dotIndex + 1);
      if (integerPart !== "0") {
        exponent = integerPart.length - 1;
        digits = (integerPart + fractionPart).replace(/0+$/, "");
      } else {
        const leadingZeros = fractionPart.match(/^0*/)[0].length;
        exponent = -(leadingZeros + 1);
        digits = fractionPart.slice(leadingZeros);
      }
    } else {
      exponent = serialized.length - 1;
      digits = serialized.replace(/0+$/, "");
    }
  }
  const sign = negative ? "-" : "";
  if (exponent >= -4 && exponent <= 16) {
    if (exponent >= 0) {
      const integerLength = exponent + 1;
      return digits.length <= integerLength
        ? sign + digits.padEnd(integerLength, "0")
        : sign + digits.slice(0, integerLength) + "." + digits.slice(integerLength);
    }
    return sign + "0." + "0".repeat(-exponent - 1) + digits;
  }
  const mantissa = digits.length === 1 ? digits : digits[0] + "." + digits.slice(1);
  const expSign = exponent >= 0 ? "+" : "-";
  const expText = String(Math.abs(exponent)).padStart(2, "0");
  return sign + mantissa + "E" + expSign + expText;
}

function requireProducerDouble(rawToken, parsedNumber) {
  const expected = formatProducerDouble(parsedNumber);
  if (expected === null || rawToken !== expected) throw invalid();
}

function parsePositiveInt64Token(rawToken, maximum = INT64_MAX) {
  if (!POSITIVE_INTEGER_TOKEN_PATTERN.test(rawToken)) throw invalid();
  const value = BigInt(rawToken);
  if (value < 1n || value > maximum) throw invalid();
  return value;
}

function requireOrdinaryUtf8Bytes(value) {
  if (!value || typeof value !== "object" || Object.prototype.toString.call(value) !== "[object Uint8Array]") {
    throw new TypeError("A Uint8Array payload is required.");
  }
  const backing = value.buffer;
  if (typeof SharedArrayBuffer === "function" && backing instanceof SharedArrayBuffer) {
    throw new TypeError("SharedArrayBuffer views are unsupported.");
  }
  if (typeof backing?.resizable === "boolean" && backing.resizable) {
    throw new TypeError("Resizable buffers are unsupported.");
  }
  const byteLength = value.byteLength;
  if (!Number.isSafeInteger(byteLength) || byteLength !== value.length) {
    throw new TypeError("The byte view is inconsistent.");
  }
  if (byteLength === 0 || byteLength > MAXIMUM_PROJECT_SNAPSHOT_UTF8_BYTES) throw invalid();
  return byteLength;
}

function requireExactShape(value, required, optional = []) {
  if (!value || typeof value !== "object" || Array.isArray(value)) throw invalid();
  const keys = Object.keys(value);
  for (const key of keys) {
    if (!required.includes(key) && !optional.includes(key)) throw invalid();
  }
  for (const key of required) {
    if (!Object.hasOwn(value, key)) throw invalid();
  }
}

function requireString(owner, key) {
  const value = owner[key];
  if (typeof value !== "string" || !strictScalarText(value)) throw invalid();
  return value;
}

function requireText(owner, key, maximumGraphemes, maximumBytes, textRuntime, allowEmpty = false) {
  const text = requireString(owner, key);
  if (text.includes("\0")) throw invalid();
  const trimmed = text.replace(/^\p{White_Space}+|\p{White_Space}+$/gu, "");
  if (!allowEmpty && trimmed.length === 0) throw invalid();
  if (text !== trimmed.normalize("NFC")) throw invalid();
  if (!UnicodeTextLimits.fits(text, maximumGraphemes, maximumBytes, textRuntime)) throw invalid();
  return text;
}

function requireGuid(owner, key) {
  const text = requireString(owner, key);
  if (!GUID_D_PATTERN.test(text) || text.toLowerCase() === ZERO_GUID) throw invalid();
  return text;
}

function requireUtcInstant(owner, key) {
  const text = requireString(owner, key);
  const match = UTC_INSTANT_PATTERN.exec(text);
  if (!match) throw invalid();
  const datePart = `${match[1]}-${match[2]}-${match[3]}T${match[4]}:${match[5]}:${match[6]}`;
  const milliseconds = Date.parse(datePart + "Z");
  if (!Number.isFinite(milliseconds) || new Date(milliseconds).toISOString().slice(0, 19) !== datePart) {
    throw invalid();
  }
  return text;
}

function requireBoolean(owner, key) {
  const value = owner[key];
  if (typeof value !== "boolean") throw invalid();
  return value;
}

function requireRows(owner, key, maximum) {
  const rows = owner[key];
  if (!Array.isArray(rows) || rows.length > maximum) throw invalid();
  return rows;
}

/** Pure inspection of a bounded raw UTF-8 schema1 connected-project snapshot. */
export function inspectProjectSnapshot(utf8, options) {
  const parseUniqueJson = options?.parseUniqueJson;
  if (typeof parseUniqueJson !== "function") {
    throw new TypeError("An explicit parseUniqueJson parser function is required.");
  }
  const byteLength = requireOrdinaryUtf8Bytes(utf8);
  if (byteLength >= 3 && utf8[0] === 0xef && utf8[1] === 0xbb && utf8[2] === 0xbf) {
    throw invalid();
  }

  let source;
  try {
    source = new TextDecoder("utf-8", { fatal: true, ignoreBOM: true }).decode(utf8);
  } catch {
    throw invalid();
  }

  let rootRevisionToken = null;
  const mediaTokens = new Map();

  let root;
  try {
    root = parseUniqueJson(source, {
      numberToken(rawToken, parsedNumber, _offset, path) {
        if (path.length === 1 && path[0] === "schemaVersion") {
          if (rawToken !== "1") throw invalid();
          return;
        }
        if (path.length === 1 && path[0] === "revision") {
          parsePositiveInt64Token(rawToken, INT64_MAX);
          rootRevisionToken = rawToken;
          return;
        }
        if (path.length === 4 && path[0] === "project" && typeof path[2] === "number") {
          if (path[1] === "observations" && path[3] === "value") {
            requireProducerDouble(rawToken, parsedNumber);
            return;
          }
          if (path[1] === "media" && (path[3] === "revision" || path[3] === "contentRevision")) {
            parsePositiveInt64Token(rawToken, INT64_MAX);
            const rowTokens = mediaTokens.get(path[2]) ?? { revision: null, contentRevision: null };
            rowTokens[path[3]] = rawToken;
            mediaTokens.set(path[2], rowTokens);
            return;
          }
          if (path[1] === "media" && path[3] === "sizeBytes") {
            parsePositiveInt64Token(rawToken, BigInt(MAXIMUM_MEDIA_SIZE_BYTES));
            return;
          }
        }
        throw invalid();
      },
    });
  } catch (error) {
    if (error instanceof ProjectSnapshotError) throw error;
    throw invalid();
  }

  const textRuntime = createTextRuntime();
  if (!textRuntime.utf8Available || !textRuntime.graphemesAvailable) throw invalid();

  requireExactShape(root, ROOT_KEYS);
  if (requireString(root, "format") !== PROJECT_SNAPSHOT_FORMAT || root.schemaVersion !== 1) throw invalid();
  if (rootRevisionToken === null || typeof root.revision !== "number") throw invalid();

  const claimedAccountId = requireGuid(root, "accountId");
  const claimedOwnerProfileId = requireGuid(root, "ownerProfileId");
  const claimedProjectId = requireGuid(root, "projectId");
  const claimedUpdatedAtUtc = requireUtcInstant(root, "updatedAtUtc");
  const claimedCapturedAtUtc = requireUtcInstant(root, "capturedAtUtc");

  const project = root.project;
  requireExactShape(project, PROJECT_KEYS);
  const claimedProjectName = requireText(project, "name", 200, 800, textRuntime, false);
  requireText(project, "description", 2000, 8000, textRuntime, true);
  requireText(project, "notes", 20000, 80000, textRuntime, true);
  requireText(project, "plan", 20000, 80000, textRuntime, true);
  const language = requireText(project, "language", 255, 512, textRuntime, false);
  if (!LanguageTags.isWellFormed(language) || LanguageTags.normalize(language) !== language) throw invalid();

  const tasks = requireRows(project, "tasks", MAXIMUM_PROJECT_SNAPSHOT_TASKS);
  const taskIds = new Set();
  for (const row of tasks) {
    requireExactShape(row, TASK_REQUIRED_KEYS, TASK_OPTIONAL_KEYS);
    const id = requireGuid(row, "id").toLowerCase();
    if (taskIds.has(id)) throw invalid();
    taskIds.add(id);
    requireText(row, "title", 200, 800, textRuntime, false);
    requireBoolean(row, "completed");
    if (Object.hasOwn(row, "expectedRevision") && row.expectedRevision !== null) throw invalid();
  }

  const observations = requireRows(project, "observations", MAXIMUM_PROJECT_SNAPSHOT_OBSERVATIONS);
  const observationIds = new Set();
  for (const row of observations) {
    requireExactShape(row, OBSERVATION_REQUIRED_KEYS, OBSERVATION_OPTIONAL_KEYS);
    const id = requireGuid(row, "id").toLowerCase();
    if (observationIds.has(id)) throw invalid();
    observationIds.add(id);
    requireText(row, "subject", 200, 800, textRuntime, false);
    requireText(row, "unit", 60, 240, textRuntime, true);
    requireText(row, "notes", 2000, 8000, textRuntime, true);
    requireUtcInstant(row, "observedAtUtc");
    if (Object.hasOwn(row, "value") && row.value !== null && (typeof row.value !== "number" || !Number.isFinite(row.value))) {
      throw invalid();
    }
  }

  const media = requireRows(project, "media", MAXIMUM_PROJECT_SNAPSHOT_MEDIA);
  const mediaIds = new Set();
  const inspectedMedia = [];
  for (let index = 0; index < media.length; index++) {
    const row = media[index];
    requireExactShape(row, MEDIA_KEYS);
    const id = requireGuid(row, "id");
    const key = id.toLowerCase();
    if (mediaIds.has(key)) throw invalid();
    mediaIds.add(key);
    const rowTokens = mediaTokens.get(index);
    if (typeof row.revision !== "number" || typeof row.contentRevision !== "number"
      || typeof row.sizeBytes !== "number" || !rowTokens?.revision || !rowTokens?.contentRevision) {
      throw invalid();
    }
    const fileName = requireText(row, "fileName", 200, 800, textRuntime, false);
    const contentType = requireString(row, "contentType");
    if (!ALLOWED_MEDIA_TYPE_SET.has(contentType)) throw invalid();
    const status = requireString(row, "status");
    if (status.length > 4096 || status.includes("\0") || !/[^\p{White_Space}]/u.test(status)) throw invalid();
    inspectedMedia.push(Object.freeze({
      id,
      revision: row.revision,
      revisionToken: rowTokens.revision,
      contentRevision: row.contentRevision,
      contentRevisionToken: rowTokens.contentRevision,
      fileName,
      contentType,
      sizeBytes: row.sizeBytes,
      status,
    }));
  }

  const coverage = root.coverage;
  requireExactShape(coverage, COVERAGE_KEYS);
  for (const key of COVERAGE_KEYS) {
    if (requireBoolean(coverage, key) !== COVERAGE_SUPPORTED_KEYS.has(key)) throw invalid();
  }

  return Object.freeze({
    format: PROJECT_SNAPSHOT_FORMAT,
    schemaVersion: PROJECT_SNAPSHOT_SCHEMA_VERSION,
    claimedAccountId,
    claimedOwnerProfileId,
    claimedProjectId,
    claimedRevision: Number(rootRevisionToken),
    claimedRevisionToken: rootRevisionToken,
    claimedUpdatedAtUtc,
    claimedCapturedAtUtc,
    claimedProjectName,
    taskCount: tasks.length,
    observationCount: observations.length,
    attachmentMetadataCount: media.length,
    media: Object.freeze(inspectedMedia),
    utf8Bytes: byteLength,
    coverage: Object.freeze({
      savedProjectIncluded: true,
      tasksIncluded: true,
      manualObservationsIncluded: true,
      attachmentMetadataIncluded: true,
      attachmentBytesIncluded: false,
      unsavedDraftsIncluded: false,
      publicationsIncluded: false,
      conversationAndAccountHistoryIncluded: false,
    }),
  });
}
