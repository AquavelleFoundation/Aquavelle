// SPDX-License-Identifier: MPL-2.0
// Copyright Aquavelle contributors.
import type { UniqueJsonOptions } from "@innvt/framework-web/json/unique-json.mjs";

export declare const PROJECT_SNAPSHOT_FORMAT: "org.innvt.aquavelle/connected-project-snapshot";
export declare const PROJECT_SNAPSHOT_SCHEMA_VERSION: 1;
export declare const MAXIMUM_PROJECT_SNAPSHOT_UTF8_BYTES: 2097152;
export declare const MAXIMUM_PROJECT_SNAPSHOT_TASKS: 100;
export declare const MAXIMUM_PROJECT_SNAPSHOT_OBSERVATIONS: 100;
export declare const MAXIMUM_PROJECT_SNAPSHOT_MEDIA: 20;
export declare const MAXIMUM_MEDIA_SIZE_BYTES: 20971520;
export declare const ALLOWED_MEDIA_CONTENT_TYPES: readonly ["image/png", "image/jpeg", "image/webp", "video/mp4"];

export type AllowedSnapshotMediaContentType = (typeof ALLOWED_MEDIA_CONTENT_TYPES)[number];

export interface ProjectSnapshotCoverage {
  readonly savedProjectIncluded: true;
  readonly tasksIncluded: true;
  readonly manualObservationsIncluded: true;
  readonly attachmentMetadataIncluded: true;
  readonly attachmentBytesIncluded: false;
  readonly unsavedDraftsIncluded: false;
  readonly publicationsIncluded: false;
  readonly conversationAndAccountHistoryIncluded: false;
}

export interface ProjectSnapshotMediaClaim {
  readonly id: string;
  readonly revision: number;
  readonly revisionToken: string;
  readonly contentRevision: number;
  readonly contentRevisionToken: string;
  readonly fileName: string;
  readonly contentType: AllowedSnapshotMediaContentType;
  readonly sizeBytes: number;
  readonly status: string;
}

export interface ProjectSnapshotInspection {
  readonly format: typeof PROJECT_SNAPSHOT_FORMAT;
  readonly schemaVersion: 1;
  readonly claimedAccountId: string;
  readonly claimedOwnerProfileId: string;
  readonly claimedProjectId: string;
  readonly claimedRevision: number;
  readonly claimedRevisionToken: string;
  readonly claimedUpdatedAtUtc: string;
  readonly claimedCapturedAtUtc: string;
  readonly claimedProjectName: string;
  readonly taskCount: number;
  readonly observationCount: number;
  readonly attachmentMetadataCount: number;
  readonly media: readonly ProjectSnapshotMediaClaim[];
  readonly utf8Bytes: number;
  readonly coverage: ProjectSnapshotCoverage;
}

export interface InspectProjectSnapshotOptions {
  readonly parseUniqueJson: (source: string, options?: UniqueJsonOptions) => unknown;
}

export declare class ProjectSnapshotError extends Error {
  constructor(message?: string);
}

export declare function formatProducerDouble(value: number): string | null;
export declare function inspectProjectSnapshot(
  utf8: Uint8Array<ArrayBufferLike>,
  options: InspectProjectSnapshotOptions,
): ProjectSnapshotInspection;
