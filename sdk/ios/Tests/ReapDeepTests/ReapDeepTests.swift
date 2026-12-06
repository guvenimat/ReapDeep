import Foundation
import XCTest
import ReapDeep

#if canImport(FoundationNetworking)
import FoundationNetworking
#endif

final class FakeTransport: HTTPTransport {
    private let lock = NSLock()
    private var stored: [URLRequest] = []
    private let handler: (URLRequest) -> Result<HTTPResponse, Error>

    init(handler: @escaping (URLRequest) -> Result<HTTPResponse, Error>) {
        self.handler = handler
    }

    var requests: [URLRequest] {
        lock.lock()
        defer { lock.unlock() }
        return stored
    }

    func send(_ request: URLRequest, completion: @escaping (Result<HTTPResponse, Error>) -> Void) {
        lock.lock()
        stored.append(request)
        lock.unlock()
        completion(handler(request))
    }
}

final class ReapDeepTests: XCTestCase {
    private let device = DeviceInfo(
        os: "iOS",
        osVersion: "17.5",
        deviceType: "Mobile",
        screenWidth: 390,
        screenHeight: 844,
        appVersion: "1.0.0",
        appBuild: "42",
        deviceModel: "iPhone15,2",
        locale: "en_US"
    )

    private func temporaryDirectory() -> URL {
        FileManager.default.temporaryDirectory.appendingPathComponent("reapdeep-tests-\(UUID().uuidString)")
    }

    private func makeClient(
        directory: URL? = nil,
        options: ReapDeepOptions? = nil,
        handler: @escaping (URLRequest) -> Result<HTTPResponse, Error>
    ) -> (ReapDeep, FakeTransport) {
        let transport = FakeTransport(handler: handler)
        let resolved = options ?? ReapDeepOptions(
            recommenderHost: "http://reco.local",
            flushAt: 100,
            flushInterval: 3600,
            deviceInfo: device
        )
        let client = ReapDeep(
            apiKey: "pk_test",
            host: "http://ingest.local/",
            options: resolved,
            transport: transport,
            storageDirectory: directory ?? temporaryDirectory()
        )
        return (client, transport)
    }

    private func body(_ request: URLRequest) -> [String: Any] {
        guard let data = request.httpBody, let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            return [:]
        }
        return object
    }

    private func waitForFlush(_ client: ReapDeep) {
        let expectation = expectation(description: "flush")
        client.flush { _ in expectation.fulfill() }
        wait(for: [expectation], timeout: 5)
    }

    func testCaptureWireFieldsAndDeviceProperties() {
        let (client, transport) = makeClient { _ in .success(HTTPResponse(statusCode: 202, headers: [:], body: Data())) }
        client.capture("button_click", properties: ["button": "purchase"])
        waitForFlush(client)

        XCTAssertEqual(transport.requests.count, 1)
        let request = transport.requests[0]
        XCTAssertEqual(request.url?.absoluteString, "http://ingest.local/capture")
        XCTAssertEqual(request.value(forHTTPHeaderField: "Content-Type"), "text/plain")

        let envelope = body(request)
        XCTAssertEqual(Set(envelope.keys), ["api_key", "sent_at", "batch"])
        XCTAssertEqual(envelope["api_key"] as? String, "pk_test")
        XCTAssertNotNil(envelope["sent_at"] as? String)

        let batch = envelope["batch"] as? [[String: Any]] ?? []
        XCTAssertEqual(batch.count, 1)
        let event = batch[0]
        XCTAssertEqual(Set(event.keys), ["event", "distinct_id", "event_id", "timestamp", "properties"])
        XCTAssertEqual(event["event"] as? String, "button_click")
        let properties = event["properties"] as? [String: Any] ?? [:]
        XCTAssertEqual(properties["button"] as? String, "purchase")
        XCTAssertEqual(properties["$lib"] as? String, "reapdeep-ios")
        XCTAssertEqual(properties["$lib_version"] as? String, ReapDeepVersion.value)
        XCTAssertEqual(properties["$os"] as? String, "iOS")
        XCTAssertEqual(properties["$device_type"] as? String, "Mobile")
        XCTAssertEqual(properties["$screen_width"] as? Int, 390)
        XCTAssertEqual(properties["$locale"] as? String, "en_US")
        XCTAssertNotNil(properties["$session_id"] as? String)
        XCTAssertNil(properties["$browser"])
        XCTAssertNil(properties["$ip"])
    }

    func testBatchingSplitsAtTheConfiguredBatchSize() {
        let options = ReapDeepOptions(
            recommenderHost: "http://reco.local",
            flushAt: 100,
            flushInterval: 3600,
            maxBatchSize: 100,
            deviceInfo: device
        )
        let (client, transport) = makeClient(options: options) { _ in .success(HTTPResponse(statusCode: 202, headers: [:], body: Data())) }
        for index in 0..<125 {
            client.capture("event_\(index)")
        }
        waitForFlush(client)
        let batches = transport.requests.map { body($0)["batch"] as? [[String: Any]] ?? [] }
        XCTAssertEqual(batches.map(\.count), [100, 25])
        XCTAssertEqual(batches.flatMap { $0 }.count, 125)
    }

    func testIdentifySendsAnonymousIdOnlyOnTransition() {
        let (client, transport) = makeClient { _ in .success(HTTPResponse(statusCode: 202, headers: [:], body: Data())) }
        let anonymous = client.getDistinctId()
        client.identify("user_1", setProperties: ["email": "a@example.com"])
        client.identify("user_1", setProperties: ["plan": "pro"])
        client.identify("user_2")
        waitForFlush(client)

        let events = transport.requests.flatMap { body($0)["batch"] as? [[String: Any]] ?? [] }
        XCTAssertEqual(events[0]["event"] as? String, "$identify")
        XCTAssertEqual(events[0]["distinct_id"] as? String, "user_1")
        let firstProperties = events[0]["properties"] as? [String: Any] ?? [:]
        XCTAssertEqual(firstProperties["$anon_distinct_id"] as? String, anonymous)
        XCTAssertEqual((firstProperties["$set"] as? [String: Any])?["email"] as? String, "a@example.com")

        XCTAssertEqual(events[1]["event"] as? String, "$set")
        XCTAssertEqual(events[1]["distinct_id"] as? String, "user_1")

        XCTAssertEqual(events[2]["event"] as? String, "$identify")
        XCTAssertEqual(events[2]["distinct_id"] as? String, "user_2")
        let thirdProperties = events[2]["properties"] as? [String: Any] ?? [:]
        XCTAssertNil(thirdProperties["$anon_distinct_id"])
    }

    func testResetCreatesNewIdentityAndSessionButKeepsQueue() {
        let directory = temporaryDirectory()
        let (client, transport) = makeClient(directory: directory) { _ in .success(HTTPResponse(statusCode: 202, headers: [:], body: Data())) }
        let oldId = client.getDistinctId()
        let oldSession = client.getSessionId()
        client.capture("before_reset")
        client.reset()
        XCTAssertNotEqual(client.getDistinctId(), oldId)
        XCTAssertNotEqual(client.getSessionId(), oldSession)
        waitForFlush(client)
        let event = (body(transport.requests[0])["batch"] as? [[String: Any]])?[0]
        XCTAssertEqual(event?["distinct_id"] as? String, oldId)

        let (next, _) = makeClient(directory: directory) { _ in .success(HTTPResponse(statusCode: 202, headers: [:], body: Data())) }
        XCTAssertEqual(next.getDistinctId(), client.getDistinctId())
    }

    func testGroupsScreenAndOptOut() {
        let (client, transport) = makeClient { _ in .success(HTTPResponse(statusCode: 202, headers: [:], body: Data())) }
        client.group("company", "acme", properties: ["plan": "pro"])
        client.capture("page")
        client.screen("Home", properties: ["screen": "home"])
        waitForFlush(client)
        let events = transport.requests.flatMap { body($0)["batch"] as? [[String: Any]] ?? [] }
        XCTAssertTrue(events.contains { $0["event"] as? String == "$groupidentify" })
        let page = events.first { $0["event"] as? String == "page" }
        let pageProperties = page?["properties"] as? [String: Any] ?? [:]
        XCTAssertEqual((pageProperties["$groups"] as? [String: Any])?["company"] as? String, "acme")
        let screen = events.first { $0["event"] as? String == "$screen" }
        XCTAssertEqual((screen?["properties"] as? [String: Any])?["$screen_name"] as? String, "Home")

        let count = transport.requests.count
        client.optOut()
        XCTAssertTrue(client.isOptedOut)
        client.capture("ignored")
        waitForFlush(client)
        XCTAssertEqual(transport.requests.count, count)
        client.optIn()
        XCTAssertFalse(client.isOptedOut)
    }

    func testQueueDropsOldestEvents() {
        let options = ReapDeepOptions(
            recommenderHost: "http://reco.local",
            flushAt: 100,
            flushInterval: 3600,
            maxQueueSize: 2,
            deviceInfo: device
        )
        let (client, transport) = makeClient(options: options) { _ in .success(HTTPResponse(statusCode: 202, headers: [:], body: Data())) }
        client.capture("old")
        client.capture("keep_1")
        client.capture("keep_2")
        waitForFlush(client)
        let events = transport.requests.flatMap { body($0)["batch"] as? [[String: Any]] ?? [] }
        XCTAssertEqual(events.compactMap { $0["event"] as? String }, ["keep_1", "keep_2"])
    }

    func testFlagsPersistIdentityAndExposeOnce() {
        let response = #"{"flags":{"checkout":"test","banner":true,"off":false}}"#
        let (client, transport) = makeClient { request in
            if request.url?.path == "/flags" {
                return .success(HTTPResponse(statusCode: 200, headers: [:], body: Data(response.utf8)))
            }
            return .success(HTTPResponse(statusCode: 202, headers: [:], body: Data()))
        }
        let anon = client.getDistinctId()
        client.identify("user_1", setProperties: ["plan": "pro"])
        let flagsExpectation = expectation(description: "flags")
        client.loadFlags(properties: ["country": "TR"]) { result in
            if case .failure(let error) = result { XCTFail("\(error)") }
            flagsExpectation.fulfill()
        }
        wait(for: [flagsExpectation], timeout: 5)

        let request = transport.requests.first { $0.url?.path == "/flags" }
        let components = URLComponents(url: request!.url!, resolvingAgainstBaseURL: false)!
        let query = Dictionary(uniqueKeysWithValues: (components.queryItems ?? []).map { ($0.name, $0.value ?? "") })
        XCTAssertEqual(query["api_key"], "pk_test")
        XCTAssertEqual(query["identity"], anon)
        let sentProperties = try! JSONSerialization.jsonObject(with: Data(query["properties"]!.utf8)) as! [String: String]
        XCTAssertEqual(sentProperties, ["plan": "pro", "country": "TR"])

        XCTAssertEqual(client.getFlag("checkout"), .variant("test"))
        XCTAssertEqual(client.isEnabled("banner"), true)
        XCTAssertFalse(client.isEnabled("off"))
        XCTAssertEqual(client.getFlag("missing"), nil)
        waitForFlush(client)
        let events = transport.requests.flatMap { body($0)["batch"] as? [[String: Any]] ?? [] }
        let exposures = events.filter { $0["event"] as? String == "$feature_flag_called" }
        XCTAssertEqual(exposures.count, 3)

        client.reset()
        let second = expectation(description: "flags after reset")
        client.loadFlags { _ in second.fulfill() }
        wait(for: [second], timeout: 5)
        let latest = transport.requests.last { $0.url?.path == "/flags" }
        let latestQuery = Dictionary(uniqueKeysWithValues: (URLComponents(url: latest!.url!, resolvingAgainstBaseURL: false)!.queryItems ?? []).map { ($0.name, $0.value ?? "") })
        XCTAssertEqual(latestQuery["identity"], anon)
    }

    func testRecommendBuildsQueryAndDecodesItems() {
        let response = #"{"model":"co_viewed","item_id":"sku-1","items":[{"item_id":"sku-2","title":"Scarf","category":"shoes","price":29.5,"currency":"EUR","url":"/p/2","image_url":"/i/2.png","score":0.4,"source":"co_viewed","reason":"Often viewed together with Shirt"}]}"#
        let (client, transport) = makeClient { _ in .success(HTTPResponse(statusCode: 200, headers: [:], body: Data(response.utf8))) }
        let expectation = expectation(description: "recommend")
        client.recommend(RecommendOptions(model: "co_viewed", itemId: "sku 1", limit: 4)) { result in
            switch result {
            case .success(let items):
                XCTAssertEqual(items.map(\.itemId), ["sku-2"])
                XCTAssertEqual(items[0].price, 29.5)
                XCTAssertEqual(items[0].reason, "Often viewed together with Shirt")
            case .failure(let error):
                XCTFail("\(error)")
            }
            expectation.fulfill()
        }
        wait(for: [expectation], timeout: 5)
        let url = transport.requests[0].url!
        let components = URLComponents(url: url, resolvingAgainstBaseURL: false)!
        let query = Dictionary(uniqueKeysWithValues: (components.queryItems ?? []).map { ($0.name, $0.value ?? "") })
        XCTAssertEqual(components.path, "/recommend")
        XCTAssertEqual(query["model"], "co_viewed")
        XCTAssertEqual(query["item_id"], "sku 1")
        XCTAssertEqual(query["limit"], "4")
    }

    func testCorruptStateIsIgnoredAndReplaced() throws {
        let directory = temporaryDirectory()
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        try Data("not json".utf8).write(to: directory.appendingPathComponent("state.json"))
        try Data("not json".utf8).write(to: directory.appendingPathComponent("queue.json"))
        let (client, _) = makeClient(directory: directory) { _ in .success(HTTPResponse(statusCode: 202, headers: [:], body: Data())) }
        XCTAssertFalse(client.getDistinctId().isEmpty)
        let newState = try Data(contentsOf: directory.appendingPathComponent("state.json"))
        XCTAssertNoThrow(try JSONSerialization.jsonObject(with: newState))
    }

    func testVersionMatchesPackageMetadata() throws {
        let root = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
        let version = try String(contentsOf: root.appendingPathComponent("sdk/ios/VERSION"), encoding: .utf8)
            .trimmingCharacters(in: .whitespacesAndNewlines)
        XCTAssertEqual(ReapDeepVersion.value, version)
    }

    func testWireFieldsMatchSharedFixture() throws {
        let root = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
        let fixtureData = try Data(contentsOf: root.appendingPathComponent("sdk/testdata/ingestion-fields.json"))
        let fixture = try XCTUnwrap(try JSONSerialization.jsonObject(with: fixtureData) as? [String: [String]])
        let (client, transport) = makeClient { _ in .success(HTTPResponse(statusCode: 202, headers: [:], body: Data())) }
        client.capture("fixture_event", properties: ["tag": "fixture"])
        waitForFlush(client)
        let envelope = body(transport.requests[0])
        XCTAssertTrue(Set(envelope.keys).isSubset(of: Set(fixture["capture_request"] ?? [])))
        let event = (envelope["batch"] as? [[String: Any]])?[0] ?? [:]
        XCTAssertTrue(Set(event.keys).isSubset(of: Set(fixture["event"] ?? [])))
    }
}
