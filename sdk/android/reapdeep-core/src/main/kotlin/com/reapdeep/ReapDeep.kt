package com.reapdeep

import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.net.URLEncoder
import java.nio.charset.StandardCharsets
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.TimeZone
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean

class ReapDeep internal constructor(
    val apiKey: String,
    host: String,
    val options: ReapDeepOptions,
    private val transport: HttpTransport,
    private val storage: Storage,
) {
    @JvmOverloads
    constructor(
        apiKey: String,
        host: String,
        options: ReapDeepOptions = ReapDeepOptions(),
        transport: HttpTransport = HttpURLConnectionTransport(),
        storageDirectory: File? = null,
    ) : this(apiKey, host, options, transport, Storage(storageDirectory ?: defaultStorageDirectory(apiKey)))

    companion object {
        const val LIB = "reapdeep-android"

        private fun defaultStorageDirectory(apiKey: String): File {
            val home = System.getProperty("user.home") ?: "."
            return File(File(home, ".reapdeep"), fnv1a(apiKey))
        }

        private fun fnv1a(value: String): String {
            var hash = -3750763034362895579L
            for (byte in value.toByteArray(StandardCharsets.UTF_8)) {
                hash = hash xor (byte.toLong() and 0xff)
                hash *= 1099511628211L
            }
            return java.lang.Long.toHexString(hash)
        }
    }

    private val host = normalizeHost(host)
    private val recommenderHost = options.recommenderHost?.let(::normalizeHost)
    private val stateLock = Any()
    private val flushLock = Any()
    private val persistLock = Any()
    private var state: State = storage.loadState() ?: State.new()
    private val queue = ArrayList<QueuedEvent>()
    private val exposureCache = mutableSetOf<String>()
    private val scheduler = Executors.newSingleThreadScheduledExecutor { runnable ->
        Thread(runnable, "reapdeep-client").apply { isDaemon = true }
    }
    private val requestExecutor = Executors.newSingleThreadExecutor { runnable ->
        Thread(runnable, "reapdeep-requests").apply { isDaemon = true }
    }
    private val persistPending = AtomicBoolean(false)
    private val retryScheduled = AtomicBoolean(false)
    @Volatile
    private var retryAttempt = 0
    @Volatile
    private var closed = false

    init {
        require(apiKey.isNotEmpty()) { "apiKey is required" }
        require(host.isNotEmpty()) { "host is required" }
        queue.addAll(storage.loadQueue().takeLast(options.maxQueueSize))
        storage.saveStateJson(state.toJson().toString())
        storage.saveQueue(queue)
        scheduler.scheduleWithFixedDelay(
            {
                try {
                    flush()
                } catch (error: Exception) {
                    report(ReapDeepError(error.message ?: "flush failed"))
                }
            },
            options.flushIntervalMs,
            options.flushIntervalMs,
            TimeUnit.MILLISECONDS,
        )
    }

    val distinctId: String
        get() = synchronized(stateLock) { state.distinctId }

    val sessionId: String
        get() = synchronized(stateLock) { state.sessionId }

    val isOptedOut: Boolean
        get() = synchronized(stateLock) { state.optedOut }

    fun getApiHost(): String = host

    fun capture(event: String, properties: Map<String, Any?> = emptyMap()) {
        if (event.isEmpty()) return
        synchronized(stateLock) {
            captureLocked(event, Json.objectOf(properties))
        }
    }

    fun screen(name: String, properties: Map<String, Any?> = emptyMap()) {
        if (name.isEmpty()) return
        val values = properties.toMutableMap()
        values["\$screen_name"] = name
        capture("\$screen", values)
    }

    fun identify(
        distinctId: String,
        setProperties: Map<String, Any?> = emptyMap(),
        setOnceProperties: Map<String, Any?> = emptyMap(),
    ) {
        if (distinctId.isEmpty()) return
        synchronized(stateLock) {
            val set = Json.objectOf(setProperties)
            val setOnce = Json.objectOf(setOnceProperties)
            applyPersonProperties(set, setOnce, emptyList())
            val previous = state.distinctId
            if (distinctId == previous) {
                if (set.length() > 0 || setOnce.length() > 0) {
                    val properties = JSONObject()
                    if (set.length() > 0) properties.put("\$set", set)
                    if (setOnce.length() > 0) properties.put("\$set_once", setOnce)
                    captureLocked("\$set", properties)
                }
                requestPersist()
                return@synchronized
            }
            val anonymous = if (state.identified) null else previous
            state.distinctId = distinctId
            state.identified = true
            val properties = JSONObject()
            if (anonymous != null) properties.put("\$anon_distinct_id", anonymous)
            if (set.length() > 0) properties.put("\$set", set)
            if (setOnce.length() > 0) properties.put("\$set_once", setOnce)
            captureLocked("\$identify", properties)
            requestPersist()
        }
    }

    fun setPersonProperties(
        set: Map<String, Any?>? = null,
        setOnce: Map<String, Any?>? = null,
        unset: List<String> = emptyList(),
    ) {
        synchronized(stateLock) {
            val setValues = Json.objectOf(set ?: emptyMap())
            val setOnceValues = Json.objectOf(setOnce ?: emptyMap())
            applyPersonProperties(setValues, setOnceValues, unset)
            val properties = JSONObject()
            if (setValues.length() > 0) properties.put("\$set", setValues)
            if (setOnceValues.length() > 0) properties.put("\$set_once", setOnceValues)
            if (unset.isNotEmpty()) properties.put("\$unset", JSONArray(unset))
            if (properties.length() > 0) captureLocked("\$set", properties)
            requestPersist()
        }
    }

    fun register(properties: Map<String, Any?>) {
        synchronized(stateLock) {
            Json.mergeInto(state.superProperties, Json.objectOf(properties))
            requestPersist()
        }
    }

    fun unregister(name: String) {
        synchronized(stateLock) {
            state.superProperties.remove(name)
            requestPersist()
        }
    }

    fun group(type: String, key: String, properties: Map<String, Any?> = emptyMap()) {
        if (!validGroupType(type) || !validGroupKey(key)) return
        synchronized(stateLock) {
            if (!state.groups.containsKey(type) && state.groups.size >= 5) return@synchronized
            state.groups[type] = key
            requestPersist()
            if (properties.isNotEmpty()) {
                captureLocked(
                    "\$groupidentify",
                    JSONObject()
                        .put("\$group_type", type)
                        .put("\$group_key", key)
                        .put("\$group_set", Json.objectOf(properties)),
                )
            }
        }
    }

    fun resetGroups() {
        synchronized(stateLock) {
            state.groups.clear()
            requestPersist()
        }
    }

    fun reset() {
        synchronized(stateLock) {
            state = State.new(anonId = state.anonId, optedOut = state.optedOut)
            requestPersist()
        }
    }

    fun optOut() {
        synchronized(stateLock) {
            state.optedOut = true
            queue.clear()
            requestPersist()
        }
    }

    fun optIn() {
        synchronized(stateLock) {
            state.optedOut = false
            requestPersist()
        }
        if (queue.isNotEmpty()) scheduleFlush(0)
    }

    fun flushAsync() {
        scheduleFlush(0)
    }

    fun flush() {
        synchronized(flushLock) {
            while (true) {
                val batch = takeBatch() ?: return
                val response = try {
                    transport.send(captureRequest(batch))
                } catch (error: Exception) {
                    requeue(batch)
                    retryAttempt += 1
                    val failure = ReapDeepError(error.message ?: "network error")
                    report(failure)
                    scheduleRetry(null)
                    return
                }
                if (response.statusCode in 200..299) {
                    retryAttempt = 0
                    continue
                }
                if (response.statusCode == 408 || response.statusCode == 429 || response.statusCode >= 500) {
                    requeue(batch)
                    retryAttempt += 1
                    val failure = ReapDeepError("ingestion did not accept the batch", response.statusCode)
                    report(failure)
                    scheduleRetry(response.headers["retry-after"])
                    return
                }
                retryAttempt = 0
                val message = if (response.statusCode == 401) "invalid project key" else "ingestion rejected the batch"
                report(ReapDeepError(message, response.statusCode))
            }
        }
    }

    fun getFlag(key: String): FlagValue? {
        synchronized(stateLock) {
            val value = state.flags[key] ?: return null
            if (!state.optedOut) {
                val token = "$key\n${exposureToken(value)}"
                if (exposureCache.add(token)) {
                    captureLocked(
                        "\$feature_flag_called",
                        JSONObject()
                            .put("\$feature_flag", key)
                            .put("\$feature_flag_response", value.exposureValue),
                    )
                }
            }
            return value
        }
    }

    fun isEnabled(key: String): Boolean = getFlag(key)?.isEnabled == true

    fun loadFlagsAsync(
        properties: Map<String, Any?> = emptyMap(),
        callback: (Result<Map<String, FlagValue>>) -> Unit,
    ) {
        submitRequest({ loadFlags(properties) }, callback)
    }

    fun loadFlags(properties: Map<String, Any?> = emptyMap()): Map<String, FlagValue> {
        val identity: String
        val encoded: String
        synchronized(stateLock) {
            if (state.optedOut) throw ReapDeepError("opted out")
            identity = state.anonId
            val merged = Json.copy(state.personProperties)
            if (properties.isNotEmpty()) Json.mergeInto(merged, Json.objectOf(properties))
            val scalar = Json.scalarObject(merged)
            if (scalar.length() > 50) throw ReapDeepError("properties can contain at most 50 values")
            encoded = scalar.toString()
            if (Json.utf8Length(encoded) > 4000) throw ReapDeepError("properties can contain at most 4000 characters")
        }
        val base = recommenderHost ?: throw ReapDeepError("recommenderHost is required")
        val query = mutableListOf(
            "api_key=${encode(apiKey)}",
            "identity=${encode(identity)}",
        )
        if (encoded != "{}") query.add("properties=${encode(encoded)}")
        val response = try {
            transport.send(TransportRequest("$base/flags?${query.joinToString("&")}", method = "GET"))
        } catch (error: Exception) {
            throw ReapDeepError(error.message ?: "network error")
        }
        if (response.statusCode != 200) throw ReapDeepError("flags request failed", response.statusCode)
        val flags = try {
            val objectValue = JSONObject(String(response.body, StandardCharsets.UTF_8)).optJSONObject("flags") ?: JSONObject()
            val result = linkedMapOf<String, FlagValue>()
            val keys = objectValue.keys()
            while (keys.hasNext()) {
                val key = keys.next()
                FlagValue.fromJson(objectValue.opt(key))?.let { result[key] = it }
            }
            result
        } catch (error: Exception) {
            throw ReapDeepError("invalid flags response")
        }
        synchronized(stateLock) {
            if (!state.optedOut) {
                state.flags = flags.toMutableMap()
                requestPersist()
            }
        }
        return flags
    }

    fun recommendAsync(
        options: RecommendOptions = RecommendOptions(),
        callback: (Result<List<RecommendationItem>>) -> Unit,
    ) {
        submitRequest({ recommend(options) }, callback)
    }

    fun recommend(options: RecommendOptions = RecommendOptions()): List<RecommendationItem> {
        if (isOptedOut) throw ReapDeepError("opted out")
        val base = recommenderHost ?: throw ReapDeepError("recommenderHost is required")
        val query = mutableListOf(
            "api_key=${encode(apiKey)}",
            "model=${encode(options.model)}",
        )
        options.itemId?.let { query.add("item_id=${encode(it)}") }
        options.category?.let { query.add("category=${encode(it)}") }
        options.limit?.let { query.add("limit=$it") }
        options.maxPerCategory?.let { query.add("max_per_category=$it") }
        options.fallback?.let { query.add("fallback=${encode(it)}") }
        options.distinctId?.let { query.add("distinct_id=${encode(it)}") }
        options.expires?.let { query.add("expires=$it") }
        options.signature?.let { query.add("signature=${encode(it)}") }
        val response = try {
            transport.send(TransportRequest("$base/recommend?${query.joinToString("&")}", method = "GET"))
        } catch (error: Exception) {
            throw ReapDeepError(error.message ?: "network error")
        }
        if (response.statusCode != 200) throw ReapDeepError("recommend request failed", response.statusCode)
        return try {
            val root = JSONObject(String(response.body, StandardCharsets.UTF_8))
            val items = root.optJSONArray("items") ?: JSONArray()
            val result = ArrayList<RecommendationItem>(items.length())
            for (index in 0 until items.length()) {
                val item = items.getJSONObject(index)
                result.add(
                    RecommendationItem(
                        itemId = item.optString("item_id"),
                        title = item.optString("title"),
                        category = item.optString("category"),
                        price = if (item.isNull("price")) null else item.optDouble("price"),
                        currency = item.optString("currency"),
                        url = item.optString("url"),
                        imageUrl = item.optString("image_url"),
                        score = item.optDouble("score"),
                        source = item.optString("source"),
                        reason = item.optString("reason").takeIf { it.isNotEmpty() },
                    ),
                )
            }
            result
        } catch (error: Exception) {
            throw ReapDeepError("invalid recommend response")
        }
    }

    fun trackPurchase(
        items: List<Map<String, Any?>>,
        orderId: String,
        properties: Map<String, Any?> = emptyMap(),
    ) {
        for (item in items) {
            val itemId = item["item_id"]?.toString() ?: continue
            if (itemId.isEmpty()) continue
            val values = properties.toMutableMap()
            values.putAll(item)
            values["order_id"] = orderId
            capture("purchase", values)
        }
    }

    fun trackRecommendationShown(
        context: RecommendationContext,
        itemIds: List<String>,
        properties: Map<String, Any?> = emptyMap(),
    ) {
        if (itemIds.isEmpty()) return
        val values = properties.toMutableMap()
        values.putAll(recommendationProperties(context))
        values["item_ids"] = itemIds
        capture("recommendation_shown", values)
    }

    fun trackRecommendationClicked(
        context: RecommendationContext,
        itemId: String,
        position: Int,
        properties: Map<String, Any?> = emptyMap(),
    ) {
        if (itemId.isEmpty()) return
        val values = properties.toMutableMap()
        values.putAll(recommendationProperties(context))
        values["item_id"] = itemId
        values["position"] = position
        capture("recommendation_clicked", values)
    }

    fun close() {
        if (closed) return
        flush()
        closed = true
        scheduler.shutdown()
        requestExecutor.shutdown()
        persistNow()
    }

    internal fun executorsShutdownForTest(): Pair<Boolean, Boolean> =
        scheduler.isShutdown to requestExecutor.isShutdown

    internal fun queueSizeForTest(): Int = synchronized(stateLock) { queue.size }

    private fun captureLocked(event: String, properties: JSONObject) {
        if (event.isEmpty() || state.optedOut) return
        val props = deviceProperties()
        Json.mergeInto(props, state.superProperties)
        Json.mergeInto(props, properties)
        if (state.groups.isNotEmpty()) {
            val groups = JSONObject()
            for ((key, value) in state.groups) groups.put(key, value)
            props.put("\$groups", groups)
        }
        props.put("\$session_id", sessionIdLocked())
        props.put("\$lib", LIB)
        props.put("\$lib_version", ReapDeepVersion.VALUE)
        enqueueLocked(
            QueuedEvent(
                event = event,
                distinctId = state.distinctId,
                eventId = UuidV7.generate(),
                timestamp = Dates.iso8601(),
                properties = props,
            ),
        )
    }

    private fun enqueueLocked(event: QueuedEvent) {
        queue.add(event)
        while (queue.size > options.maxQueueSize) queue.removeAt(0)
        requestPersist()
        if (queue.size >= options.flushAt && retryAttempt == 0) scheduleFlush(0)
    }

    private fun applyPersonProperties(
        set: JSONObject,
        setOnce: JSONObject,
        unset: List<String>,
    ) {
        val onceKeys = setOnce.keys()
        while (onceKeys.hasNext()) {
            val key = onceKeys.next()
            if (!state.personProperties.has(key)) state.personProperties.put(key, setOnce.get(key))
        }
        Json.mergeInto(state.personProperties, set)
        for (key in unset) state.personProperties.remove(key)
    }

    private fun takeBatch(): List<QueuedEvent>? = synchronized(stateLock) {
        if (state.optedOut) {
            if (queue.isNotEmpty()) {
                queue.clear()
                requestPersist()
            }
            return@synchronized null
        }
        if (queue.isEmpty()) return@synchronized null
        val size = minOf(options.maxBatchSize, queue.size)
        val batch = ArrayList<QueuedEvent>(queue.subList(0, size))
        repeat(size) { queue.removeAt(0) }
        requestPersist()
        batch
    }

    private fun requeue(batch: List<QueuedEvent>) {
        synchronized(stateLock) {
            if (state.optedOut) {
                queue.clear()
            } else {
                queue.addAll(0, batch)
                while (queue.size > options.maxQueueSize) queue.removeAt(0)
            }
            requestPersist()
        }
    }

    private fun captureRequest(batch: List<QueuedEvent>): TransportRequest {
        val array = JSONArray()
        for (event in batch) array.put(event.toJson())
        val body = JSONObject()
            .put("api_key", apiKey)
            .put("sent_at", Dates.iso8601())
            .put("batch", array)
            .toString()
            .toByteArray(StandardCharsets.UTF_8)
        return TransportRequest(
            url = "$host/capture",
            method = "POST",
            headers = mapOf("Content-Type" to "text/plain"),
            body = body,
        )
    }

    private fun requestPersist() {
        if (closed) return
        persistPending.set(true)
        try {
            scheduler.execute { persistIfNeeded() }
        } catch (_: Exception) {
        }
    }

    private fun persistIfNeeded() {
        if (closed) return
        if (!persistPending.compareAndSet(true, false)) return
        val snapshot = synchronized(stateLock) {
            state.toJson().toString() to queue.toList()
        }
        synchronized(persistLock) {
            if (closed) return
            storage.saveStateJson(snapshot.first)
            storage.saveQueue(snapshot.second)
        }
    }

    private fun persistNow() {
        val snapshot = synchronized(stateLock) {
            state.toJson().toString() to queue.toList()
        }
        synchronized(persistLock) {
            storage.saveStateJson(snapshot.first)
            storage.saveQueue(snapshot.second)
        }
    }

    private fun <T> submitRequest(
        block: () -> T,
        callback: (Result<T>) -> Unit,
    ) {
        try {
            requestExecutor.execute {
                val result = try {
                    Result.success(block())
                } catch (error: Exception) {
                    Result.failure(error)
                }
                try {
                    callback(result)
                } catch (_: Exception) {
                }
            }
        } catch (_: Exception) {
            try {
                callback(Result.failure(ReapDeepError("client is closed")))
            } catch (_: Exception) {
            }
        }
    }

    private fun scheduleFlush(delayMs: Long) {
        if (closed) return
        try {
            scheduler.schedule(
                {
                    try {
                        flush()
                    } catch (error: Exception) {
                        report(ReapDeepError(error.message ?: "flush failed"))
                    }
                },
                delayMs,
                TimeUnit.MILLISECONDS,
            )
        } catch (_: Exception) {
        }
    }

    private fun scheduleRetry(retryAfter: String?) {
        if (!retryScheduled.compareAndSet(false, true)) return
        val backoff = minOf(60_000.0, 1000.0 * Math.pow(2.0, (maxOf(0, retryAttempt - 1)).toDouble()))
        val delay = maxOf(backoff, retryAfterMillis(retryAfter) ?: 0.0).toLong()
        try {
            scheduler.schedule(
                {
                    retryScheduled.set(false)
                    try {
                        flush()
                    } catch (error: Exception) {
                        report(ReapDeepError(error.message ?: "flush failed"))
                    }
                },
                delay,
                TimeUnit.MILLISECONDS,
            )
        } catch (_: Exception) {
            retryScheduled.set(false)
        }
    }

    private fun sessionIdLocked(): String {
        val now = System.currentTimeMillis()
        if (now - state.lastActivity > options.sessionTimeoutMs ||
            now - state.sessionStart > options.maxSessionLengthMs
        ) {
            state.sessionId = UuidV7.generate(now)
            state.sessionStart = now
        }
        state.lastActivity = now
        requestPersist()
        return state.sessionId
    }

    private fun deviceProperties(): JSONObject = JSONObject()
        .put("\$os", options.deviceInfo.os)
        .put("\$os_version", options.deviceInfo.osVersion)
        .put("\$device_type", options.deviceInfo.deviceType)
        .put("\$screen_width", options.deviceInfo.screenWidth)
        .put("\$screen_height", options.deviceInfo.screenHeight)
        .put("\$app_version", options.deviceInfo.appVersion)
        .put("\$app_build", options.deviceInfo.appBuild)
        .put("\$device_model", options.deviceInfo.deviceModel)
        .put("\$locale", options.deviceInfo.locale)

    private fun report(error: ReapDeepError) {
        try {
            options.onError?.invoke(error)
        } catch (_: Exception) {
        }
    }

    private fun exposureToken(value: FlagValue): String = when (value) {
        FlagValue.True -> "true"
        FlagValue.False -> "false"
        is FlagValue.Variant -> value.value
    }

    private fun recommendationProperties(context: RecommendationContext): Map<String, Any?> {
        val result = mutableMapOf<String, Any?>(
            "model" to context.model,
            "placement" to context.placement,
        )
        context.sourceItemId?.let { result["source_item_id"] = it }
        return result
    }

    private fun normalizeHost(value: String): String = value.trim().trimEnd('/')

    private fun encode(value: String): String = URLEncoder.encode(value, "UTF-8")

    private fun retryAfterMillis(value: String?): Double? {
        if (value.isNullOrBlank()) return null
        value.toDoubleOrNull()?.let { return maxOf(0.0, it * 1000) }
        return try {
            val format = SimpleDateFormat("EEE, dd MMM yyyy HH:mm:ss zzz", Locale.US)
            format.timeZone = TimeZone.getTimeZone("UTC")
            val date = format.parse(value) ?: return null
            maxOf(0.0, (date.time - Date().time).toDouble())
        } catch (_: Exception) {
            null
        }
    }

    private fun validGroupType(type: String): Boolean = Regex("^[a-z][a-z0-9_]{0,39}$").matches(type)

    private fun validGroupKey(key: String): Boolean = key.isNotEmpty() && Json.utf8Length(key) <= 200
}
