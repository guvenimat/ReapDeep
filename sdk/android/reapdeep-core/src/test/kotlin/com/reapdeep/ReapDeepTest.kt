package com.reapdeep

import org.json.JSONArray
import org.json.JSONObject
import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertFalse
import org.junit.jupiter.api.Assertions.assertNotEquals
import org.junit.jupiter.api.Assertions.assertNotNull
import org.junit.jupiter.api.Assertions.assertNull
import org.junit.jupiter.api.Assertions.assertThrows
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test
import java.io.File
import java.nio.charset.StandardCharsets
import java.nio.file.Files
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

class ReapDeepTest {
    private val device = DeviceInfo(
        os = "Android",
        osVersion = "14",
        deviceType = "Mobile",
        screenWidth = 411,
        screenHeight = 891,
        appVersion = "1.0.0",
        appBuild = "42",
        deviceModel = "Pixel 8",
        locale = "en_US",
    )

    private class FakeTransport(
        private val handler: (TransportRequest) -> TransportResponse,
    ) : HttpTransport {
        val requests = mutableListOf<TransportRequest>()

        override fun send(request: TransportRequest): TransportResponse {
            requests.add(request)
            return handler(request)
        }
    }

    private fun temporaryDirectory(): File = Files.createTempDirectory("reapdeep-android-test").toFile()

    private class CountingStorage(directory: File) : Storage(directory) {
        var stateWrites = 0
        var queueWrites = 0
        var lastQueue: List<QueuedEvent> = emptyList()

        override fun saveStateJson(value: String) {
            stateWrites++
            super.saveStateJson(value)
        }

        override fun saveQueue(events: List<QueuedEvent>) {
            queueWrites++
            lastQueue = events.toList()
            super.saveQueue(events)
        }
    }

    private fun makeClient(
        directory: File = temporaryDirectory(),
        options: ReapDeepOptions = ReapDeepOptions(
            recommenderHost = "http://reco.local",
            flushAt = 100,
            flushIntervalMs = 3_600_000,
            deviceInfo = device,
        ),
        storage: Storage? = null,
        handler: (TransportRequest) -> TransportResponse = {
            TransportResponse(202)
        },
    ): Pair<ReapDeep, FakeTransport> {
        val transport = FakeTransport(handler)
        val client = if (storage == null) {
            ReapDeep("pk_test", "http://ingest.local/", options, transport, directory)
        } else {
            ReapDeep("pk_test", "http://ingest.local/", options, transport, storage)
        }
        return client to transport
    }

    private fun envelope(request: TransportRequest): JSONObject =
        JSONObject(String(request.body ?: ByteArray(0), StandardCharsets.UTF_8))

    private fun events(transport: FakeTransport): List<JSONObject> {
        val result = mutableListOf<JSONObject>()
        for (request in transport.requests.filter { it.url.endsWith("/capture") && it.body != null }) {
            val batch = envelope(request).optJSONArray("batch") ?: JSONArray()
            for (index in 0 until batch.length()) result.add(batch.getJSONObject(index))
        }
        return result
    }

    private fun testdata(name: String): File {
        var directory = File("").absoluteFile
        while (true) {
            val candidate = File(directory, "sdk/testdata/$name")
            if (candidate.isFile) return candidate
            directory = directory.parentFile ?: break
        }
        return File("../..", "testdata/$name")
    }

    private fun gradleProperties(): File {
        var directory = File("").absoluteFile
        while (true) {
            val candidate = File(directory, "sdk/android/gradle.properties")
            if (candidate.isFile) return candidate
            directory = directory.parentFile ?: break
        }
        return File("../gradle.properties")
    }



    @Test
    fun `captures coalesce persistence and close stores the queue`() {
        val directory = temporaryDirectory()
        val storage = CountingStorage(directory)
        val options = ReapDeepOptions(
            recommenderHost = "http://reco.local",
            flushAt = 1000,
            flushIntervalMs = 3_600_000,
            deviceInfo = device,
        )
        val (client, _) = makeClient(options = options, storage = storage)
        repeat(100) { client.capture("persisted_$it") }
        Thread.sleep(300)
        assertEquals(100, client.queueSizeForTest())
        assertEquals(100, storage.lastQueue.size)
        assertTrue(storage.queueWrites < 20)
        client.close()
        assertEquals(0, client.queueSizeForTest())
        assertEquals(0, storage.lastQueue.size)
    }

    @Test
    fun `flushAsync sends queued events without blocking the caller`() {
        val entered = CountDownLatch(1)
        val release = CountDownLatch(1)
        val completed = CountDownLatch(1)
        val (client, transport) = makeClient { _ ->
            entered.countDown()
            release.await(5, TimeUnit.SECONDS)
            completed.countDown()
            TransportResponse(202)
        }
        client.capture("async_event")
        val started = System.nanoTime()
        client.flushAsync()
        val elapsed = System.nanoTime() - started
        assertTrue(elapsed < 500_000_000)
        assertTrue(entered.await(2, TimeUnit.SECONDS))
        release.countDown()
        assertTrue(completed.await(2, TimeUnit.SECONDS))
        assertEquals(1, transport.requests.size)
        client.close()
    }

    @Test
    fun `loadFlagsAsync delivers the flags through the callback`() {
        val flagsJson = """{"flags":{"checkout":"test"}}"""
        val (client, _) = makeClient { request ->
            if (request.url.contains("/flags?")) {
                TransportResponse(200, body = flagsJson.toByteArray(StandardCharsets.UTF_8))
            } else {
                TransportResponse(202)
            }
        }
        val latch = CountDownLatch(1)
        var result: Result<Map<String, FlagValue>>? = null
        client.loadFlagsAsync { result = it; latch.countDown() }
        assertTrue(latch.await(3, TimeUnit.SECONDS))
        assertEquals(FlagValue.Variant("test"), result?.getOrNull()?.get("checkout"))
        client.close()
    }

    @Test
    fun `close shuts down both executors`() {
        val (client, _) = makeClient()
        client.close()
        val (scheduler, requests) = client.executorsShutdownForTest()
        assertTrue(scheduler)
        assertTrue(requests)
    }

    @Test
    fun `capture carries the documented wire fields and device properties`() {
        val (client, transport) = makeClient()
        client.capture("button_click", mapOf("button" to "purchase"))
        client.flush()

        assertEquals(1, transport.requests.size)
        val request = transport.requests[0]
        assertEquals("http://ingest.local/capture", request.url)
        assertEquals("text/plain", request.headers["Content-Type"])
        val body = envelope(request)
        assertEquals(setOf("api_key", "sent_at", "batch"), body.keys().asSequence().toSet())
        assertEquals("pk_test", body.getString("api_key"))
        val event = events(transport).single()
        assertEquals(setOf("event", "distinct_id", "event_id", "timestamp", "properties"), event.keys().asSequence().toSet())
        val properties = event.getJSONObject("properties")
        assertEquals("purchase", properties.getString("button"))
        assertEquals("reapdeep-android", properties.getString("\$lib"))
        assertEquals(ReapDeepVersion.VALUE, properties.getString("\$lib_version"))
        assertEquals("Android", properties.getString("\$os"))
        assertEquals("Mobile", properties.getString("\$device_type"))
        assertEquals(411, properties.getInt("\$screen_width"))
        assertEquals("en_US", properties.getString("\$locale"))
        assertNotNull(properties.getString("\$session_id"))
        assertFalse(properties.has("\$browser"))
        assertFalse(properties.has("\$ip"))
        client.close()
    }

    @Test
    fun `flush splits at maximum batch size`() {
        val options = ReapDeepOptions(
            recommenderHost = "http://reco.local",
            flushAt = 1000,
            flushIntervalMs = 3_600_000,
            maxBatchSize = 100,
            deviceInfo = device,
        )
        val (client, transport) = makeClient(options = options)
        repeat(125) { client.capture("event_$it") }
        client.flush()
        assertEquals(listOf(100, 25), transport.requests.map { envelope(it).getJSONArray("batch").length() })
        client.close()
    }

    @Test
    fun `identify sends the anonymous id only on transition`() {
        val (client, transport) = makeClient()
        val anonymous = client.distinctId
        client.identify("user_1", mapOf("email" to "a@example.com"))
        client.identify("user_1", mapOf("plan" to "pro"))
        client.identify("user_2")
        client.flush()

        val captured = events(transport)
        assertEquals("\$identify", captured[0].getString("event"))
        assertEquals("user_1", captured[0].getString("distinct_id"))
        assertEquals(anonymous, captured[0].getJSONObject("properties").getString("\$anon_distinct_id"))
        assertEquals("\$set", captured[1].getString("event"))
        assertEquals("\$identify", captured[2].getString("event"))
        assertFalse(captured[2].getJSONObject("properties").has("\$anon_distinct_id"))
        client.close()
    }

    @Test
    fun `reset creates a new identity and session but keeps the queue`() {
        val directory = temporaryDirectory()
        val (client, transport) = makeClient(directory = directory)
        val oldId = client.distinctId
        val oldSession = client.sessionId
        client.capture("before_reset")
        client.reset()
        assertNotEquals(oldId, client.distinctId)
        assertNotEquals(oldSession, client.sessionId)
        client.flush()
        assertEquals(oldId, events(transport).single().getString("distinct_id"))
        client.close()

        val (reloaded, _) = makeClient(directory = directory)
        assertEquals(client.distinctId, reloaded.distinctId)
        reloaded.close()
    }

    @Test
    fun `groups screen and opt out`() {
        val (client, transport) = makeClient()
        client.group("company", "acme", mapOf("plan" to "pro"))
        client.capture("page")
        client.screen("Home", mapOf("screen" to "home"))
        client.flush()
        val captured = events(transport)
        assertTrue(captured.any { it.getString("event") == "\$groupidentify" })
        val page = captured.first { it.getString("event") == "page" }
        assertEquals("acme", page.getJSONObject("properties").getJSONObject("\$groups").getString("company"))
        val screen = captured.first { it.getString("event") == "\$screen" }
        assertEquals("Home", screen.getJSONObject("properties").getString("\$screen_name"))

        val count = transport.requests.size
        client.optOut()
        assertTrue(client.isOptedOut)
        client.capture("ignored")
        client.flush()
        assertEquals(count, transport.requests.size)
        client.optIn()
        assertFalse(client.isOptedOut)
        client.close()
    }

    @Test
    fun `queue drops the oldest event beyond the limit`() {
        val options = ReapDeepOptions(
            recommenderHost = "http://reco.local",
            flushAt = 1000,
            flushIntervalMs = 3_600_000,
            maxQueueSize = 2,
            deviceInfo = device,
        )
        val (client, transport) = makeClient(options = options)
        client.capture("old")
        client.capture("keep_1")
        client.capture("keep_2")
        client.flush()
        assertEquals(listOf("keep_1", "keep_2"), events(transport).map { it.getString("event") })
        client.close()
    }

    @Test
    fun `flags use the anonymous identity persist and expose once per process`() {
        val flagsJson = """{"flags":{"checkout":"test","banner":true,"off":false}}"""
        val (client, transport) = makeClient { request ->
            if (request.url.contains("/flags?")) {
                TransportResponse(200, body = flagsJson.toByteArray(StandardCharsets.UTF_8))
            } else {
                TransportResponse(202)
            }
        }
        val anonymous = client.distinctId
        client.identify("user_1", mapOf("plan" to "pro"))
        client.loadFlags(mapOf("country" to "TR"))
        val flagsRequest = transport.requests.first { it.url.contains("/flags?") }
        assertTrue(flagsRequest.url.contains("identity=$anonymous"))
        val propertiesJson = flagsRequest.url.substringAfter("properties=").substringBefore("&")
        val properties = JSONObject(java.net.URLDecoder.decode(propertiesJson, "UTF-8"))
        assertEquals("pro", properties.getString("plan"))
        assertEquals("TR", properties.getString("country"))

        assertEquals(FlagValue.Variant("test"), client.getFlag("checkout"))
        assertTrue(client.isEnabled("banner"))
        assertFalse(client.isEnabled("off"))
        assertNull(client.getFlag("missing"))
        client.flush()
        assertEquals(3, events(transport).count { it.getString("event") == "\$feature_flag_called" })

        client.reset()
        client.loadFlags()
        val resetFlags = transport.requests.last { it.url.contains("/flags?") }
        assertTrue(resetFlags.url.contains("identity=$anonymous"))
        client.close()
    }

    @Test
    fun `recommend builds the query and decodes items`() {
        val response = """{"model":"co_viewed","item_id":"sku-1","items":[{"item_id":"sku-2","title":"Scarf","category":"shoes","price":29.5,"currency":"EUR","url":"/p/2","image_url":"/i/2.png","score":0.4,"source":"co_viewed","reason":"Often viewed together with Shirt"}]}"""
        val (client, transport) = makeClient { _ ->
            TransportResponse(200, body = response.toByteArray(StandardCharsets.UTF_8))
        }
        val items = client.recommend(RecommendOptions(model = "co_viewed", itemId = "sku 1", limit = 4))
        assertEquals(listOf("sku-2"), items.map { it.itemId })
        assertEquals(29.5, items.single().price)
        assertEquals("Often viewed together with Shirt", items.single().reason)
        val url = transport.requests.single().url
        assertTrue(url.contains("/recommend?"))
        assertTrue(url.contains("model=co_viewed"))
        assertEquals("sku 1", java.net.URLDecoder.decode(url.substringAfter("item_id=").substringBefore("&"), "UTF-8"))
        client.close()
    }

    @Test
    fun `corrupt state files are ignored and replaced`() {
        val directory = temporaryDirectory()
        File(directory, "state.json").writeText("not json")
        File(directory, "queue.json").writeText("not json")
        val (client, _) = makeClient(directory = directory)
        assertTrue(client.distinctId.isNotEmpty())
        val state = JSONObject(File(directory, "state.json").readText())
        assertNotNull(state.getString("distinctId"))
        client.close()
    }

    @Test
    fun `version matches gradle metadata`() {
        val version = gradleProperties().readLines()
            .first { it.startsWith("version=") }
            .substringAfter("=")
        assertEquals(ReapDeepVersion.VALUE, version)
    }

    @Test
    fun `uuidv7 has the expected shape`() {
        val uuid = UuidV7.generate()
        assertTrue(Regex("^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$").matches(uuid))
    }

    @Test
    fun `wire fields match the shared fixture`() {
        val fixture = JSONObject(testdata("ingestion-fields.json").readText())
        val (client, transport) = makeClient()
        client.capture("fixture_event", mapOf("tag" to "fixture"))
        client.flush()
        val body = envelope(transport.requests.single())
        val captureFields = fixture.getJSONArray("capture_request").toSet()
        val eventFields = fixture.getJSONArray("event").toSet()
        assertTrue(body.keys().asSequence().toSet().containsAll(captureFields))
        assertTrue(body.keys().asSequence().toSet().all { it in captureFields })
        val event = events(transport).single()
        assertTrue(event.keys().asSequence().toSet().all { it in eventFields })
        client.close()
    }

    private fun JSONArray.toSet(): Set<String> {
        val result = mutableSetOf<String>()
        for (index in 0 until length()) result.add(getString(index))
        return result
    }
}
