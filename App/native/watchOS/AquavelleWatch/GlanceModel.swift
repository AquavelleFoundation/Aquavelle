// SPDX-License-Identifier: MPL-2.0
// Copyright Aquavelle contributors.
import Foundation
import Combine

@MainActor
final class GlanceModel: ObservableObject {
    enum Status: String { case empty, hidden, ready, expired, unavailable, invalid }
    enum ContinuationStatus: String { case idle, requesting, opened, refused, unknown }
    @Published private(set) var status: Status = .empty
    @Published private(set) var visibleCopy: ProjectGlance?
    @Published private(set) var phoneReachable = false
    @Published private(set) var continuationStatus: ContinuationStatus = .idle
    private var heldCopy: ProjectGlance?
    private var deadline: TimeInterval = 0
    private var activeSince: TimeInterval?
    private var activeEpoch = UUID()
    private struct Offer { let transfer: UUID; let nonce: UUID; let epoch: UUID; let deadline: TimeInterval }
    private var pendingOffer: Offer?
    private var session: WatchSession?
    private var expiryTask: Task<Void, Never>?
    private var expiryEpoch = UUID()
    private var pendingContinuation: UUID?
    private var continuationAttempted = false
    var canContinueOnPhone: Bool {
        activeSince != nil && visibleCopy != nil && phoneReachable && !continuationAttempted && isHeldCopyCurrent()
    }

    func start() {
        guard session == nil else { return }
        let owner = WatchSession(model: self); session = owner; owner.activate()
    }
    func setActive(_ active: Bool) {
        activeSince = active ? ProcessInfo.processInfo.systemUptime : nil
        activeEpoch = UUID(); pendingOffer = nil
        visibleCopy = nil
        expiryTask?.cancel(); expiryTask = nil
        invalidate(.empty) // Reactivation never resurrects a previous display grant or continuation intent.
    }
    func connectivityChanged(reachable: Bool, companionInstalled: Bool) {
        if phoneReachable && !reachable {
            invalidate(.unavailable)
        }
        phoneReachable = reachable
        if !companionInstalled { invalidate(.unavailable) }
    }
    func invalidate(_ newStatus: Status) {
        expiryTask?.cancel(); expiryTask = nil; expiryEpoch = UUID()
        visibleCopy = nil; heldCopy = nil; pendingOffer = nil; deadline = 0; status = newStatus
        pendingContinuation = nil; continuationAttempted = false; continuationStatus = .idle
        // Retirement hides local presentation; it never claims that an entered
        // phone request was cancelled, undone or natively settled.
    }

    func offer(transfer: UUID, arrivedAt: TimeInterval) -> UUID? {
        guard let activeSince, arrivedAt >= activeSince, phoneReachable else { return nil }
        let offer = Offer(transfer: transfer, nonce: UUID(), epoch: activeEpoch,
                          deadline: ProcessInfo.processInfo.systemUptime + 15)
        pendingOffer = offer
        return offer.nonce
    }
    /// A receipt means only this exact in-memory copy was accepted, not save, navigation or permission.
    func requestFailed(transfer: UUID, nonce: UUID) {
        guard let offer = pendingOffer, offer.transfer == transfer, offer.nonce == nonce else { return }
        invalidate(.unavailable)
    }
    func receive(_ data: Data, arrivedAt: TimeInterval, expectedTransfer: UUID, expectedNonce: UUID, reply: (Data) -> Void) {
        guard let activeSince, arrivedAt >= activeSince, let offer = pendingOffer,
              offer.transfer == expectedTransfer, offer.nonce == expectedNonce,
              offer.epoch == activeEpoch, ProcessInfo.processInfo.systemUptime < offer.deadline,
              phoneReachable else { reply(Data([0])); return }
        pendingOffer = nil // A challenged receive is one-use, including malformed/refused payload.
        do {
            let now = Date(), copy = try ProjectGlance.read(data, now: now,
                expectedTransfer: offer.transfer, expectedRecipient: offer.nonce)
            // Close the previous presentation before installing another scope.
            visibleCopy = nil; pendingContinuation = nil; continuationAttempted = false; continuationStatus = .idle
            heldCopy = copy // Replay admission is the one-use offer/nonce/active epoch, never global wall-clock ordering.
            deadline = ProcessInfo.processInfo.systemUptime + min(ProjectGlance.maximumAge, copy.expiresAt.timeIntervalSince(now))
            status = .hidden // Incoming private content always needs an explicit on-watch reveal.
            startExpiryObservation()
            reply(Data([1]))
        } catch { reply(Data([0])) } // Invalid/replayed input never replaces the accepted current presentation.
    }
    func reveal() {
        guard activeSince != nil, isHeldCopyCurrent(), let copy = heldCopy else { invalidate(.expired); return }
        visibleCopy = copy; status = .ready
    }
    func forget() { invalidate(.empty) }
    func continueOnActivePhone() {
        guard canContinueOnPhone, let copy = visibleCopy, let session else { return }
        let original = UUID(), epoch = activeEpoch, transfer = copy.transferID
        pendingContinuation = original; continuationAttempted = true; continuationStatus = .requesting
        session.requestContinuation(transfer: transfer) { [weak self] result in
            guard let self, self.pendingContinuation == original, self.activeEpoch == epoch,
                  self.activeSince != nil, self.isHeldCopyCurrent(), self.visibleCopy?.transferID == transfer else { return }
            self.pendingContinuation = nil
            switch result {
            case .opened: self.continuationStatus = .opened
            case .refused: self.continuationStatus = .refused
            case .unknown: self.continuationStatus = .unknown
            }
        }
    }
    private func isHeldCopyCurrent() -> Bool {
        guard let copy = heldCopy else { return false }
        return Date() < copy.expiresAt && ProcessInfo.processInfo.systemUptime < deadline
    }
    private func startExpiryObservation() {
        expiryTask?.cancel(); expiryTask = nil; expiryEpoch = UUID()
        guard activeSince != nil, heldCopy != nil else { return }
        let originalEpoch = expiryEpoch
        expiryTask = Task { [weak self] in
            while !Task.isCancelled {
                do { try await Task.sleep(nanoseconds: 1_000_000_000) } catch { return }
                guard let self, self.expiryEpoch == originalEpoch, self.activeSince != nil else { return }
                if self.heldCopy != nil && !self.isHeldCopyCurrent() { self.invalidate(.expired); return }
                if self.heldCopy == nil { self.expiryTask = nil; return }
            }
        }
    }
}
