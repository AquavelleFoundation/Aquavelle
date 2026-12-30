// SPDX-License-Identifier: MPL-2.0
// Copyright Aquavelle contributors.
import Foundation
import WatchConnectivity

/// No retained transport or unsolicited private Data push. The Watch requests a
/// copy with content-free IDs; private bytes arrive only on that request's reply.
final class WatchSession: NSObject, WCSessionDelegate {
    enum ContinuationResult { case opened, refused, unknown }
    private weak var model: GlanceModel?
    init(model: GlanceModel) { self.model = model; super.init() }
    private final class OriginalContinuation {
        let message: [String: Any]
        var completion: (@MainActor (ContinuationResult) -> Void)?
        init(transfer: UUID, completion: @escaping @MainActor (ContinuationResult) -> Void) {
            message = ["kind": "aquavelle.glance.continue.v1", "transfer": transfer.uuidString.lowercased()]
            self.completion = completion
        }
    }
    @MainActor private var continuation: OriginalContinuation?
    @MainActor func requestContinuation(transfer: UUID, completion: @escaping @MainActor (ContinuationResult) -> Void) {
        guard continuation == nil, WCSession.isSupported() else { completion(.refused); return }
        let session = WCSession.default
        guard session.activationState == .activated,
              session.isReachable, session.isCompanionAppInstalled else { completion(.refused); return }
        let original = OriginalContinuation(transfer: transfer, completion: completion)
        continuation = original
        session.sendMessage(original.message, replyHandler: { reply in
            Task { @MainActor [self, original] in
                let result: ContinuationResult
                let raw = reply.count == 1 ? reply["result"] as? NSString : nil
                if let raw, raw.length == 6, (raw as String) == "opened" { result = .opened }
                else if let raw, raw.length == 7, (raw as String) == "refused" { result = .refused }
                else { result = .unknown }
                settleContinuation(original, result: result)
            }
        }, errorHandler: { _ in
            Task { @MainActor [self, original] in
                // Delivery may already have navigated the phone. Do not turn a
                // transport error into refusal/success, retry or cancellation.
                settleContinuation(original, result: .unknown)
            }
        })
        // This original owner/input survives local expiry, retirement and model
        // deallocation until an actual native reply/error callback settles it.
    }
    @MainActor private func settleContinuation(_ original: OriginalContinuation, result: ContinuationResult) {
        guard let completion = original.completion else { return }
        original.completion = nil
        if continuation === original { continuation = nil }
        completion(result)
    }
    private final class OriginalOfferReply {
        private let lock = NSLock()
        private var pending: (([String: Any]) -> Void)?
        init(_ reply: @escaping ([String: Any]) -> Void) { pending = reply }
        func finish(accepted: Bool, nonce: UUID? = nil) {
            lock.lock(); let original = pending; pending = nil; lock.unlock()
            guard let original else { return }
            if let nonce { original(["accepted": accepted, "nonce": nonce.uuidString.lowercased()]) }
            else { original(["accepted": false]) }
        }
    }
    func activate() {
        guard WCSession.isSupported() else {
            Task { @MainActor [weak model] in model?.invalidate(.unavailable) }; return
        }
        WCSession.default.delegate = self; WCSession.default.activate()
    }
    func session(_ session: WCSession, activationDidCompleteWith activationState: WCSessionActivationState, error: Error?) {
        let ready = activationState == .activated && error == nil
        Task { @MainActor [weak model] in
            guard ready, session.activationState == .activated else { model?.invalidate(.unavailable); return }
            model?.invalidate(.empty)
            model?.connectivityChanged(reachable: session.isReachable, companionInstalled: session.isCompanionAppInstalled)
        }
    }
    func sessionReachabilityDidChange(_ session: WCSession) {
        Task { @MainActor [weak model] in model?.connectivityChanged(reachable: session.isReachable, companionInstalled: session.isCompanionAppInstalled) }
    }
    func sessionCompanionAppInstalledDidChange(_ session: WCSession) {
        Task { @MainActor [weak model] in model?.connectivityChanged(reachable: session.isReachable, companionInstalled: session.isCompanionAppInstalled) }
    }
    func session(_ session: WCSession, didReceiveMessage message: [String: Any], replyHandler: @escaping ([String: Any]) -> Void) {
        let arrivedAt = ProcessInfo.processInfo.systemUptime
        let originalReply = OriginalOfferReply(replyHandler)
        guard session.activationState == .activated, session.isCompanionAppInstalled, message.count == 2,
              message["kind"] as? String == "aquavelle.glance.offer.v1",
              let nativeTransfer = message["transfer"] as? NSString, nativeTransfer.length == 36,
              let transfer = UUID(uuidString: nativeTransfer as String), transfer.uuidString.lowercased() == (nativeTransfer as String),
              (nativeTransfer as String) != "00000000-0000-0000-0000-000000000000" else { originalReply.finish(accepted: false); return }
        Task { @MainActor [weak model] in
            guard session.activationState == .activated, session.isReachable, session.isCompanionAppInstalled,
                  let nonce = model?.offer(transfer: transfer, arrivedAt: arrivedAt) else { originalReply.finish(accepted: false); return }
            // Exactly72 ASCII bytes, no title/project/account/device secret or private content.
            let request = Data((transfer.uuidString.lowercased() + nonce.uuidString.lowercased()).utf8)
            session.sendMessageData(request, replyHandler: { data in
                let receivedAt = ProcessInfo.processInfo.systemUptime
                Task { @MainActor [weak model] in
                    _ = request // Retain this original native request input through its actual callback.
                    guard session.activationState == .activated, session.isReachable, session.isCompanionAppInstalled,
                          data.count <= ProjectGlance.maximumWireBytes, let model else {
                        originalReply.finish(accepted: false, nonce: nonce); return
                    }
                    model.receive(data, arrivedAt: receivedAt, expectedTransfer: transfer, expectedNonce: nonce) { receipt in
                        originalReply.finish(accepted: receipt == Data([1]), nonce: nonce)
                    }
                }
            }, errorHandler: { _ in
                Task { @MainActor [weak model] in
                    _ = request
                    model?.requestFailed(transfer: transfer, nonce: nonce)
                    originalReply.finish(accepted: false, nonce: nonce)
                }
            })
            // Invalidation/expiry is not native callback settlement. The original
            // request callbacks retain and eventually settle the original offer;
            // there is no invented timeout, detached retry or success on cancellation.
        }
    }
}
