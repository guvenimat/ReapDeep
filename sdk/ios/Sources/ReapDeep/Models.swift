import Foundation

public struct ReapDeepError: Error, Equatable, CustomStringConvertible {
    public let message: String
    public let statusCode: Int?

    public init(_ message: String, statusCode: Int? = nil) {
        self.message = message
        self.statusCode = statusCode
    }

    public var description: String {
        if let statusCode { return "\(message) (HTTP \(statusCode))" }
        return message
    }
}

public struct ReapDeepOptions {
    public var recommenderHost: String?
    public var flushAt: Int
    public var flushInterval: TimeInterval
    public var maxBatchSize: Int
    public var maxQueueSize: Int
    public var sessionTimeout: TimeInterval
    public var maxSessionLength: TimeInterval
    public var deviceInfo: DeviceInfo
    public var onError: ((ReapDeepError) -> Void)?

    public init(
        recommenderHost: String? = nil,
        flushAt: Int = 20,
        flushInterval: TimeInterval = 30,
        maxBatchSize: Int = 100,
        maxQueueSize: Int = 1000,
        sessionTimeout: TimeInterval = 30 * 60,
        maxSessionLength: TimeInterval = 24 * 60 * 60,
        deviceInfo: DeviceInfo = .current,
        onError: ((ReapDeepError) -> Void)? = nil
    ) {
        self.recommenderHost = recommenderHost
        self.flushAt = max(1, flushAt)
        self.flushInterval = max(1, flushInterval)
        self.maxBatchSize = max(1, maxBatchSize)
        self.maxQueueSize = max(1, maxQueueSize)
        self.sessionTimeout = max(1, sessionTimeout)
        self.maxSessionLength = max(1, maxSessionLength)
        self.deviceInfo = deviceInfo
        self.onError = onError
    }
}

public struct RecommendationContext {
    public var model: String
    public var placement: String
    public var sourceItemId: String?

    public init(model: String, placement: String, sourceItemId: String? = nil) {
        self.model = model
        self.placement = placement
        self.sourceItemId = sourceItemId
    }
}

public struct RecommendOptions {
    public var model: String
    public var itemId: String?
    public var category: String?
    public var limit: Int?
    public var maxPerCategory: Int?
    public var fallback: String?
    public var distinctId: String?
    public var expires: Int64?
    public var signature: String?

    public init(
        model: String = "popular",
        itemId: String? = nil,
        category: String? = nil,
        limit: Int? = nil,
        maxPerCategory: Int? = nil,
        fallback: String? = nil,
        distinctId: String? = nil,
        expires: Int64? = nil,
        signature: String? = nil
    ) {
        self.model = model
        self.itemId = itemId
        self.category = category
        self.limit = limit
        self.maxPerCategory = maxPerCategory
        self.fallback = fallback
        self.distinctId = distinctId
        self.expires = expires
        self.signature = signature
    }
}

public struct RecommendationItem: Codable, Equatable, Sendable {
    public let itemId: String
    public let title: String
    public let category: String
    public let price: Double?
    public let currency: String
    public let url: String
    public let imageUrl: String
    public let score: Double
    public let source: String
    public let reason: String?

    enum CodingKeys: String, CodingKey {
        case itemId = "item_id"
        case title
        case category
        case price
        case currency
        case url
        case imageUrl = "image_url"
        case score
        case source
        case reason
    }
}

struct RecommendResponse: Codable {
    let model: String
    let itemId: String?
    let items: [RecommendationItem]

    enum CodingKeys: String, CodingKey {
        case model
        case itemId = "item_id"
        case items
    }
}

struct FlagsResponse: Codable {
    let flags: [String: FlagValue]
}

struct QueuedEvent: Codable, Equatable {
    let event: String
    let distinctId: String
    let eventId: String
    let timestamp: String
    let properties: [String: JSONValue]

    enum CodingKeys: String, CodingKey {
        case event
        case distinctId = "distinct_id"
        case eventId = "event_id"
        case timestamp
        case properties
    }
}

struct State: Codable {
    var distinctId: String
    var anonId: String
    var sessionId: String
    var sessionStart: Date
    var lastActivity: Date
    var identified: Bool
    var superProperties: [String: JSONValue]
    var personProperties: [String: JSONValue]
    var groups: [String: String]
    var optedOut: Bool
    var flags: [String: FlagValue]

    static func new(anonId: String? = nil, optedOut: Bool = false) -> State {
        let now = Date()
        let id = UuidV7.generate()
        return State(
            distinctId: id,
            anonId: anonId ?? id,
            sessionId: UuidV7.generate(),
            sessionStart: now,
            lastActivity: now,
            identified: false,
            superProperties: [:],
            personProperties: [:],
            groups: [:],
            optedOut: optedOut,
            flags: [:]
        )
    }
}

enum UuidV7 {
    static func generate(now: Date = Date()) -> String {
        var bytes = [UInt8](repeating: 0, count: 16)
        var generator = SystemRandomNumberGenerator()
        for index in 6..<16 {
            bytes[index] = UInt8.random(in: 0...255, using: &generator)
        }
        let milliseconds = UInt64(now.timeIntervalSince1970 * 1000)
        for index in 0..<6 {
            bytes[index] = UInt8((milliseconds >> (8 * (5 - index))) & 0xff)
        }
        bytes[6] = (bytes[6] & 0x0f) | 0x70
        bytes[8] = (bytes[8] & 0x3f) | 0x80
        let hex = bytes.map { String(format: "%02x", $0) }.joined()
        return "\(hex.prefix(8))-\(hex.dropFirst(8).prefix(4))-\(hex.dropFirst(12).prefix(4))-\(hex.dropFirst(16).prefix(4))-\(hex.dropFirst(20))"
    }
}

enum Dates {
    static func iso8601(_ date: Date) -> String {
        let formatter = ISO8601DateFormatter()
        formatter.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        return formatter.string(from: date)
    }
}
