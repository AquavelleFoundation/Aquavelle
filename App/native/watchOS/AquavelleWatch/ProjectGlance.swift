// SPDX-License-Identifier: MPL-2.0
// Copyright Aquavelle contributors.
import Foundation

/// A private, read-only local-workspace copy. Identifiers here confer no authority.
/// This product payload is proposed; the common transport/continuity boundary is not selected.
struct ProjectGlance: Sendable {
    static let maximumWireBytes = 65_536
    static let maximumTasks = 50
    static let maximumAge: TimeInterval = 120
    let transferID: UUID
    let projectID: UUID
    let title: String
    let copiedAtMilliseconds: Int64
    let copiedAt: Date
    let expiresAt: Date
    let tasks: [TaskGlance]

    struct TaskGlance: Identifiable, Sendable {
        let id: UUID
        let title: String
        let completed: Bool
    }

    enum InvalidCopy: Error { case malformed, expired }

    static func read(_ data: Data, now: Date, expectedTransfer: UUID, expectedRecipient: UUID) throws -> ProjectGlance {
        guard data.count <= maximumWireBytes else { throw InvalidCopy.malformed }
        var reader = Reader(bytes: Array(data))
        guard try reader.readBytes(8) == Array("AQWATCH1".utf8) else { throw InvalidCopy.malformed }
        let transferID = try reader.uuid(), recipient = try reader.uuid(), projectID = try reader.uuid()
        guard transferID == expectedTransfer, recipient == expectedRecipient else { throw InvalidCopy.malformed }
        let copiedMillis = try reader.int64(), expiresMillis = try reader.int64()
        // Bounded before arithmetic/Date conversion. This is a display lease, never an auth claim.
        let nowMillis = now.timeIntervalSince1970 * 1_000
        guard copiedMillis >= 0, expiresMillis > copiedMillis,
              expiresMillis - copiedMillis <= 120_000,
              Double(copiedMillis) <= nowMillis + 60_000,
              Double(expiresMillis) > nowMillis else { throw InvalidCopy.expired }
        let title = try reader.title()
        let count = Int(try reader.uint16())
        guard count <= maximumTasks else { throw InvalidCopy.malformed }
        var tasks: [TaskGlance] = [], identities: Set<UUID> = []
        for _ in 0..<count {
            let id = try reader.uuid(), flag = try reader.byte()
            guard flag <= 1, identities.insert(id).inserted else { throw InvalidCopy.malformed }
            tasks.append(TaskGlance(id: id, title: try reader.title(), completed: flag == 1))
        }
        guard reader.finished else { throw InvalidCopy.malformed }
        return ProjectGlance(transferID: transferID, projectID: projectID, title: title,
                            copiedAtMilliseconds: copiedMillis, copiedAt: Date(timeIntervalSince1970: Double(copiedMillis) / 1_000),
                            expiresAt: Date(timeIntervalSince1970: Double(expiresMillis) / 1_000), tasks: tasks)
    }

    private struct Reader {
        let bytes: [UInt8]
        private(set) var offset = 0
        var finished: Bool { offset == bytes.count }
        mutating func readBytes(_ count: Int) throws -> [UInt8] {
            guard count >= 0, count <= bytes.count - offset else { throw InvalidCopy.malformed }
            let value = Array(bytes[offset..<(offset + count)]); offset += count; return value
        }
        mutating func byte() throws -> UInt8 { try readBytes(1)[0] }
        mutating func uint16() throws -> UInt16 {
            let b = try readBytes(2); return UInt16(b[0]) << 8 | UInt16(b[1])
        }
        mutating func int64() throws -> Int64 {
            let b = try readBytes(8)
            var result: UInt64 = 0
            for value in b { result = (result << 8) | UInt64(value) }
            return Int64(bitPattern: result)
        }
        mutating func uuid() throws -> UUID {
            let raw = try readBytes(36)
            guard raw.allSatisfy({ $0 < 128 }), let text = String(bytes: raw, encoding: .ascii),
                  let value = UUID(uuidString: text), value.uuidString.lowercased() == text,
                  text != "00000000-0000-0000-0000-000000000000" else { throw InvalidCopy.malformed }
            return value
        }
        mutating func title() throws -> String {
            let count = Int(try uint16())
            guard count > 0, count <= 800, let text = String(bytes: try readBytes(count), encoding: .utf8),
                  !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { throw InvalidCopy.malformed }
            return text // Never normalize, abbreviate, or slice the saved Unicode value.
        }
    }
}
