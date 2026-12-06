import Foundation

#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

public final class ReapDeep {
    public static let lib = "reapdeep-ios"

    private let apiKey: String
    private let host: String
    private let recommenderHost: String?
    private let options: ReapDeepOptions
    private let transport: HTTPTransport
    private let storage: Storage
    private let workQueue: DispatchQueue
    private var state: State
    private var events: [QueuedEvent]
    private var sending = false
    private var retryAttempt = 0
    private var retryScheduled = false
    private var timer: DispatchSourceTimer?
    private var waiters: [(ReapDeepError?) -> Void] = []
    private var exposureCache: Set<String> = []

    public convenience init(apiKey: String, host: String, options: ReapDeepOptions = ReapDeepOptions()) {
        self.init(apiKey: apiKey, host: host, options: options, transport: URLSessionTransport(), storageDirectory: nil)
    }

    public init(
        apiKey: String,
        host: String,
        options: ReapDeepOptions = ReapDeepOptions(),
        transport: HTTPTransport,
        storageDirectory: URL? = nil
    ) {
        self.apiKey = apiKey
        self.host = Self.normalizedHost(host)
        self.recommenderHost = options.recommenderHost.map(Self.normalizedHost)
        self.options = options
        self.transport = transport
        self.workQueue = DispatchQueue(label: "com.reapdeep.ios.client")
        let directory = storageDirectory ?? Self.defaultStorageDirectory(apiKey: apiKey)
        let storage = try! Storage(directory: directory)
        self.storage = storage
        self.state = storage.loadState() ?? State.new()
        self.events = Array(storage.loadQueue().suffix(options.maxQueueSize))
        storage.saveState(self.state)
        storage.saveQueue(self.events)
        startTimer()
    }

    deinit {
        timer?.cancel()
    }

    public var isOptedOut: Bool {
        workQueue.sync { state.optedOut }
    }

    public func getDistinctId() -> String {
        workQueue.sync { state.distinctId }
    }

    public func getSessionId() -> String {
        workQueue.sync { state.sessionId }
    }

    public func getApiKey() -> String {
        apiKey
    }

    public func getApiHost() -> String {
        host
    }

    public func capture(_ event: String, properties: [String: JSONValue]? = nil) {
        workQueue.async {
            self.captureLocked(event, properties: properties ?? [:])
        }
    }

    public func screen(_ name: String, properties: [String: JSONValue]? = nil) {
        guard !name.isEmpty else { return }
        var props = properties ?? [:]
        props["$screen_name"] = .string(name)
        capture("$screen", properties: props)
    }

    public func identify(
        _ distinctId: String,
        setProperties: [String: JSONValue]? = nil,
        setOnceProperties: [String: JSONValue]? = nil
    ) {
        guard !distinctId.isEmpty else { return }
        workQueue.async {
            let set = setProperties ?? [:]
            let setOnce = setOnceProperties ?? [:]
            for (key, value) in set {
                self.state.personProperties[key] = value
            }
            for (key, value) in setOnce where self.state.personProperties[key] == nil {
                self.state.personProperties[key] = value
            }
            let previous = self.state.distinctId
            if distinctId == previous {
                if !set.isEmpty || !setOnce.isEmpty {
                    var props: [String: JSONValue] = [:]
                    if !set.isEmpty { props["$set"] = .object(set) }
                    if !setOnce.isEmpty { props["$set_once"] = .object(setOnce) }
                    self.captureLocked("$set", properties: props)
                }
                self.saveStateLocked()
                return
            }
            let anon = self.state.identified ? nil : previous
            self.state.distinctId = distinctId
            self.state.identified = true
            var props: [String: JSONValue] = [:]
            if let anon { props["$anon_distinct_id"] = .string(anon) }
            if !set.isEmpty { props["$set"] = .object(set) }
            if !setOnce.isEmpty { props["$set_once"] = .object(setOnce) }
            self.captureLocked("$identify", properties: props)
        }
    }

    public func setPersonProperties(
        set: [String: JSONValue]? = nil,
        setOnce: [String: JSONValue]? = nil,
        unset: [String]? = nil
    ) {
        workQueue.async {
            let setValues = set ?? [:]
            let setOnceValues = setOnce ?? [:]
            let unsetValues = unset ?? []
            for (key, value) in setOnceValues where self.state.personProperties[key] == nil {
                self.state.personProperties[key] = value
            }
            for (key, value) in setValues {
                self.state.personProperties[key] = value
            }
            for key in unsetValues {
                self.state.personProperties.removeValue(forKey: key)
            }
            var props: [String: JSONValue] = [:]
            if !setValues.isEmpty { props["$set"] = .object(setValues) }
            if !setOnceValues.isEmpty { props["$set_once"] = .object(setOnceValues) }
            if !unsetValues.isEmpty { props["$unset"] = .array(unsetValues.map { .string($0) }) }
            if !props.isEmpty { self.captureLocked("$set", properties: props) }
            self.saveStateLocked()
        }
    }

    public func register(_ properties: [String: JSONValue]) {
        workQueue.async {
            for (key, value) in properties {
                self.state.superProperties[key] = value
            }
            self.saveStateLocked()
        }
    }

    public func unregister(_ name: String) {
        workQueue.async {
            self.state.superProperties.removeValue(forKey: name)
            self.saveStateLocked()
        }
    }

    public func group(_ type: String, _ key: String, properties: [String: JSONValue]? = nil) {
        guard Self.validGroupType(type), Self.validGroupKey(key) else { return }
        workQueue.async {
            if self.state.groups[type] == nil && self.state.groups.count >= 5 { return }
            self.state.groups[type] = key
            self.saveStateLocked()
            if let properties, !properties.isEmpty {
                self.captureLocked("$groupidentify", properties: [
                    "$group_type": .string(type),
                    "$group_key": .string(key),
                    "$group_set": .object(properties),
                ])
            }
        }
    }

    public func resetGroups() {
        workQueue.async {
            self.state.groups = [:]
            self.saveStateLocked()
        }
    }

    public func reset() {
        workQueue.async {
            self.state = State.new(anonId: self.state.anonId, optedOut: self.state.optedOut)
            self.saveStateLocked()
        }
    }

    public func optOut() {
        workQueue.async {
            self.state.optedOut = true
            self.events = []
            self.saveStateLocked()
            self.saveQueueLocked()
        }
    }

    public func optIn() {
        workQueue.async {
            self.state.optedOut = false
            self.saveStateLocked()
            if !self.events.isEmpty {
                self.flushLocked(completion: nil)
            }
        }
    }

    public func flush(completion: @escaping (ReapDeepError?) -> Void) {
        workQueue.async {
            self.flushLocked(completion: completion)
        }
    }

    public func flush() async {
        await withCheckedContinuation { continuation in
            flush(completion: { _ in continuation.resume() })
        }
    }

    public func close() {
        workQueue.async {
            self.timer?.cancel()
            self.timer = nil
        }
    }

    public func loadFlags(properties: [String: JSONValue]? = nil) async throws -> [String: FlagValue] {
        try await withCheckedThrowingContinuation { continuation in
            loadFlags(properties: properties) { result in
                continuation.resume(with: result.mapError { $0 as Error })
            }
        }
    }

    public func loadFlags(
        properties: [String: JSONValue]? = nil,
        completion: @escaping (Result<[String: FlagValue], ReapDeepError>) -> Void
    ) {
        workQueue.async {
            if self.state.optedOut {
                completion(.failure(ReapDeepError("opted out")))
                return
            }
            guard let recommenderHost = self.recommenderHost else {
                completion(.failure(ReapDeepError("recommenderHost is required")))
                return
            }
            var merged = self.state.personProperties
            if let properties {
                for (key, value) in properties { merged[key] = value }
            }
            let scalar = merged.filter { key, value in
                _ = key
                switch value {
                case .string, .bool, .int, .double: return true
                default: return false
                }
            }
            guard scalar.count <= 50 else {
                completion(.failure(ReapDeepError("properties can contain at most 50 values")))
                return
            }
            let encoded = try? JSONEncoder().encode(JSONValue.object(scalar))
            let json = encoded.flatMap { String(data: $0, encoding: .utf8) } ?? "{}"
            guard json.utf8.count <= 4000 else {
                completion(.failure(ReapDeepError("properties can contain at most 4000 characters")))
                return
            }
            var query = [
                URLQueryItem(name: "api_key", value: self.apiKey),
                URLQueryItem(name: "identity", value: self.state.anonId),
            ]
            if !scalar.isEmpty {
                query.append(URLQueryItem(name: "properties", value: json))
            }
            guard let url = Self.makeURL(host: recommenderHost, path: "/flags", query: query) else {
                completion(.failure(ReapDeepError("invalid recommender host")))
                return
            }
            var request = URLRequest(url: url)
            request.httpMethod = "GET"
            self.transport.send(request) { result in
                self.workQueue.async {
                    switch result {
                    case .failure(let error):
                        completion(.failure(ReapDeepError(error.localizedDescription)))
                    case .success(let response):
                        guard response.statusCode == 200 else {
                            completion(.failure(ReapDeepError("flags request failed", statusCode: response.statusCode)))
                            return
                        }
                        guard let decoded = try? JSONDecoder().decode(FlagsResponse.self, from: response.body) else {
                            completion(.failure(ReapDeepError("invalid flags response")))
                            return
                        }
                        if !self.state.optedOut {
                            self.state.flags = decoded.flags
                            self.saveStateLocked()
                        }
                        completion(.success(decoded.flags))
                    }
                }
            }
        }
    }

    public func getFlag(_ key: String) -> FlagValue? {
        let result: (value: FlagValue, expose: Bool)? = workQueue.sync {
            guard let value = self.state.flags[key] else { return nil }
            guard !self.state.optedOut else { return (value, false) }
            let token = "\(key)\n\(Self.exposureToken(value))"
            return (value, self.exposureCache.insert(token).inserted)
        }
        guard let result else { return nil }
        if result.expose {
            let properties: [String: JSONValue] = [
                "$feature_flag": .string(key),
                "$feature_flag_response": result.value.exposureValue,
            ]
            workQueue.async {
                self.captureLocked("$feature_flag_called", properties: properties)
            }
        }
        return result.value
    }

    public func isEnabled(_ key: String) -> Bool {
        getFlag(key)?.isEnabled == true
    }

    public func recommend(_ options: RecommendOptions = RecommendOptions()) async throws -> [RecommendationItem] {
        try await withCheckedThrowingContinuation { continuation in
            recommend(options) { result in
                continuation.resume(with: result.mapError { $0 as Error })
            }
        }
    }


    public func recommend(
        model: String = "popular",
        itemId: String? = nil,
        category: String? = nil,
        limit: Int? = nil,
        maxPerCategory: Int? = nil,
        fallback: String? = nil,
        distinctId: String? = nil,
        expires: Int64? = nil,
        signature: String? = nil
    ) async throws -> [RecommendationItem] {
        try await recommend(RecommendOptions(
            model: model,
            itemId: itemId,
            category: category,
            limit: limit,
            maxPerCategory: maxPerCategory,
            fallback: fallback,
            distinctId: distinctId,
            expires: expires,
            signature: signature
        ))
    }

    public func recommend(
        _ options: RecommendOptions = RecommendOptions(),
        completion: @escaping (Result<[RecommendationItem], ReapDeepError>) -> Void
    ) {
        workQueue.async {
            guard !self.state.optedOut else {
                completion(.failure(ReapDeepError("opted out")))
                return
            }
            guard let recommenderHost = self.recommenderHost else {
                completion(.failure(ReapDeepError("recommenderHost is required")))
                return
            }
            var query = [
                URLQueryItem(name: "api_key", value: self.apiKey),
                URLQueryItem(name: "model", value: options.model),
            ]
            if let itemId = options.itemId { query.append(URLQueryItem(name: "item_id", value: itemId)) }
            if let category = options.category { query.append(URLQueryItem(name: "category", value: category)) }
            if let limit = options.limit { query.append(URLQueryItem(name: "limit", value: String(limit))) }
            if let maxPerCategory = options.maxPerCategory {
                query.append(URLQueryItem(name: "max_per_category", value: String(maxPerCategory)))
            }
            if let fallback = options.fallback { query.append(URLQueryItem(name: "fallback", value: fallback)) }
            if let distinctId = options.distinctId { query.append(URLQueryItem(name: "distinct_id", value: distinctId)) }
            if let expires = options.expires { query.append(URLQueryItem(name: "expires", value: String(expires))) }
            if let signature = options.signature { query.append(URLQueryItem(name: "signature", value: signature)) }
            guard let url = Self.makeURL(host: recommenderHost, path: "/recommend", query: query) else {
                completion(.failure(ReapDeepError("invalid recommender host")))
                return
            }
            var request = URLRequest(url: url)
            request.httpMethod = "GET"
            self.transport.send(request) { result in
                self.workQueue.async {
                    switch result {
                    case .failure(let error):
                        completion(.failure(ReapDeepError(error.localizedDescription)))
                    case .success(let response):
                        guard response.statusCode == 200 else {
                            completion(.failure(ReapDeepError("recommend request failed", statusCode: response.statusCode)))
                            return
                        }
                        guard let decoded = try? JSONDecoder().decode(RecommendResponse.self, from: response.body) else {
                            completion(.failure(ReapDeepError("invalid recommend response")))
                            return
                        }
                        completion(.success(decoded.items))
                    }
                }
            }
        }
    }

    public func trackPurchase(
        items: [[String: JSONValue]],
        orderId: String,
        properties: [String: JSONValue]? = nil
    ) {
        for item in items {
            guard item["item_id"]?.stringValue?.isEmpty == false else { continue }
            var props = properties ?? [:]
            for (key, value) in item { props[key] = value }
            props["order_id"] = .string(orderId)
            capture("purchase", properties: props)
        }
    }

    public func trackRecommendationShown(
        _ context: RecommendationContext,
        itemIds: [String],
        properties: [String: JSONValue]? = nil
    ) {
        guard !itemIds.isEmpty else { return }
        var props = properties ?? [:]
        for (key, value) in Self.recommendationProperties(context) { props[key] = value }
        props["item_ids"] = .array(itemIds.map { .string($0) })
        capture("recommendation_shown", properties: props)
    }

    public func trackRecommendationClicked(
        _ context: RecommendationContext,
        itemId: String,
        position: Int,
        properties: [String: JSONValue]? = nil
    ) {
        guard !itemId.isEmpty else { return }
        var props = properties ?? [:]
        for (key, value) in Self.recommendationProperties(context) { props[key] = value }
        props["item_id"] = .string(itemId)
        props["position"] = .int(position)
        capture("recommendation_clicked", properties: props)
    }

    private func captureLocked(_ event: String, properties: [String: JSONValue]) {
        guard !event.isEmpty, !state.optedOut else { return }
        var props = deviceProperties()
        for (key, value) in state.superProperties { props[key] = value }
        for (key, value) in properties { props[key] = value }
        if !state.groups.isEmpty {
            props["$groups"] = .object(state.groups.mapValues { .string($0) })
        }
        props["$session_id"] = .string(sessionIdLocked())
        props["$lib"] = .string(Self.lib)
        props["$lib_version"] = .string(ReapDeepVersion.value)
        enqueueLocked(QueuedEvent(
            event: event,
            distinctId: state.distinctId,
            eventId: UuidV7.generate(),
            timestamp: Dates.iso8601(Date()),
            properties: props
        ))
    }

    private func enqueueLocked(_ event: QueuedEvent) {
        events.append(event)
        if events.count > options.maxQueueSize {
            events.removeFirst(events.count - options.maxQueueSize)
        }
        saveQueueLocked()
        if events.count >= options.flushAt, retryAttempt == 0, !sending {
            flushLocked(completion: nil)
        }
    }

    private func flushLocked(completion: ((ReapDeepError?) -> Void)?) {
        if let completion { waiters.append(completion) }
        guard !state.optedOut else {
            events = []
            saveQueueLocked()
            finishFlush(nil)
            return
        }
        guard !sending else { return }
        guard !events.isEmpty else {
            finishFlush(nil)
            return
        }
        sending = true
        let batch = Array(events.prefix(options.maxBatchSize))
        events.removeFirst(batch.count)
        saveQueueLocked()
        let body = Self.body(apiKey: apiKey, events: batch)
        var request = URLRequest(url: URL(string: host + "/capture")!)
        request.httpMethod = "POST"
        request.httpBody = body
        request.setValue("text/plain", forHTTPHeaderField: "Content-Type")
        transport.send(request) { result in
            self.workQueue.async {
                self.sending = false
                if self.state.optedOut {
                    self.saveQueueLocked()
                    self.finishFlush(nil)
                    return
                }
                switch result {
                case .failure(let error):
                    self.events.insert(contentsOf: batch, at: 0)
                    self.saveQueueLocked()
                    self.retryAttempt += 1
                    let failure = ReapDeepError(error.localizedDescription)
                    self.report(failure)
                    self.scheduleRetry()
                    self.finishFlush(failure)
                case .success(let response):
                    if (200...299).contains(response.statusCode) {
                        self.retryAttempt = 0
                        self.saveQueueLocked()
                        if self.events.isEmpty {
                            self.finishFlush(nil)
                        } else {
                            self.flushLocked(completion: nil)
                        }
                        return
                    }
                    if response.statusCode == 408 || response.statusCode == 429 || response.statusCode >= 500 {
                        self.events.insert(contentsOf: batch, at: 0)
                        self.saveQueueLocked()
                        self.retryAttempt += 1
                        let failure = ReapDeepError("ingestion did not accept the batch", statusCode: response.statusCode)
                        self.report(failure)
                        self.scheduleRetry(response.headers["retry-after"])
                        self.finishFlush(failure)
                        return
                    }
                    self.retryAttempt = 0
                    self.saveQueueLocked()
                    let message = response.statusCode == 401 ? "invalid project key" : "ingestion rejected the batch"
                    let failure = ReapDeepError(message, statusCode: response.statusCode)
                    self.report(failure)
                    self.finishFlush(failure)
                }
            }
        }
    }

    private func finishFlush(_ error: ReapDeepError?) {
        let current = waiters
        waiters = []
        for waiter in current { waiter(error) }
    }

    private func scheduleRetry(_ retryAfter: String? = nil) {
        guard !retryScheduled else { return }
        retryScheduled = true
        let backoff = min(60.0, pow(2.0, Double(max(0, retryAttempt - 1))))
        let delay = max(backoff, Self.retryAfterSeconds(retryAfter) ?? 0)
        workQueue.asyncAfter(deadline: .now() + delay) {
            self.retryScheduled = false
            if !self.sending, !self.events.isEmpty, !self.state.optedOut {
                self.flushLocked(completion: nil)
            }
        }
    }

    private func startTimer() {
        let timer = DispatchSource.makeTimerSource(queue: workQueue)
        timer.schedule(deadline: .now() + options.flushInterval, repeating: options.flushInterval)
        timer.setEventHandler { [weak self] in
            self?.flushLocked(completion: nil)
        }
        timer.resume()
        self.timer = timer
    }

    private func sessionIdLocked() -> String {
        let now = Date()
        if now.timeIntervalSince(state.lastActivity) > options.sessionTimeout ||
            now.timeIntervalSince(state.sessionStart) > options.maxSessionLength {
            state.sessionId = UuidV7.generate()
            state.sessionStart = now
        }
        state.lastActivity = now
        saveStateLocked()
        return state.sessionId
    }

    private func deviceProperties() -> [String: JSONValue] {
        let device = options.deviceInfo
        return [
            "$os": .string(device.os),
            "$os_version": .string(device.osVersion),
            "$device_type": .string(device.deviceType),
            "$screen_width": .int(device.screenWidth),
            "$screen_height": .int(device.screenHeight),
            "$app_version": .string(device.appVersion),
            "$app_build": .string(device.appBuild),
            "$device_model": .string(device.deviceModel),
            "$locale": .string(device.locale),
        ]
    }

    private func saveStateLocked() {
        storage.saveState(state)
    }

    private func saveQueueLocked() {
        storage.saveQueue(events)
    }

    private func report(_ error: ReapDeepError) {
        options.onError?(error)
    }

    private static func body(apiKey: String, events: [QueuedEvent]) -> Data {
        let envelope = Envelope(apiKey: apiKey, sentAt: Dates.iso8601(Date()), batch: events)
        return (try? JSONEncoder().encode(envelope)) ?? Data()
    }

    private struct Envelope: Codable {
        let apiKey: String
        let sentAt: String
        let batch: [QueuedEvent]

        enum CodingKeys: String, CodingKey {
            case apiKey = "api_key"
            case sentAt = "sent_at"
            case batch
        }
    }

    private static func normalizedHost(_ host: String) -> String {
        var value = host.trimmingCharacters(in: .whitespacesAndNewlines)
        while value.hasSuffix("/") { value.removeLast() }
        return value
    }

    private static func makeURL(host: String, path: String, query: [URLQueryItem]) -> URL? {
        var components = URLComponents(string: host + path)
        components?.queryItems = query
        return components?.url
    }

    private static func validGroupType(_ type: String) -> Bool {
        type.range(of: "^[a-z][a-z0-9_]{0,39}$", options: .regularExpression) != nil
    }

    private static func validGroupKey(_ key: String) -> Bool {
        !key.isEmpty && key.utf8.count <= 200
    }

    private static func exposureToken(_ value: FlagValue) -> String {
        switch value {
        case .bool(let enabled): return enabled ? "true" : "false"
        case .variant(let variant): return variant
        }
    }

    private static func retryAfterSeconds(_ value: String?) -> TimeInterval? {
        guard let value else { return nil }
        if let seconds = TimeInterval(value) { return max(0, seconds) }
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = TimeZone(secondsFromGMT: 0)
        formatter.dateFormat = "EEE, dd MMM yyyy HH:mm:ss zzz"
        if let date = formatter.date(from: value) {
            return max(0, date.timeIntervalSinceNow)
        }
        return nil
    }

    private static func recommendationProperties(_ context: RecommendationContext) -> [String: JSONValue] {
        var props: [String: JSONValue] = [
            "model": .string(context.model),
            "placement": .string(context.placement),
        ]
        if let sourceItemId = context.sourceItemId {
            props["source_item_id"] = .string(sourceItemId)
        }
        return props
    }

    private static func defaultStorageDirectory(apiKey: String) -> URL {
        let base: URL
        #if os(iOS) || os(tvOS) || os(watchOS)
        base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? FileManager.default.temporaryDirectory
        #else
        base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent(".local/share")
        #endif
        let hash = Fnv1a.hash(apiKey)
        return base.appendingPathComponent("ReapDeep").appendingPathComponent(hash)
    }

    private enum Fnv1a {
        static func hash(_ value: String) -> String {
            var hash: UInt64 = 14695981039346656037
            for byte in value.utf8 {
                hash ^= UInt64(byte)
                hash = hash &* 1099511628211
            }
            return String(format: "%016llx", hash)
        }
    }
}
