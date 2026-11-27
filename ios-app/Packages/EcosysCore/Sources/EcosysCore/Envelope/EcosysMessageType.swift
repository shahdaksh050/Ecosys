import Foundation

public enum EcosysMessageType: String, Codable, Sendable, CaseIterable {
    case pairHello = "pair.hello"
    case pairConfirm = "pair.confirm"
    case ping = "ping"
    case statusUpdate = "status.update"
    case airdropOffer = "airdrop.offer"
    case airdropAck = "airdrop.ack"
    case airdropCancel = "airdrop.cancel"
    case handoffOpen = "handoff.open"
    case clipboardSync = "clipboard.sync"
    case focusSync = "focus.sync"
    case scanRequest = "scan.request"
    case scanResult = "scan.result"
    case sketchRequest = "sketch.request"
    case sketchResult = "sketch.result"
}
