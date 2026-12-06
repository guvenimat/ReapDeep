package com.reapdeep

import org.json.JSONObject

object ReapDeepVersion {
    const val VALUE = "0.1.0"
}

data class DeviceInfo(
    val os: String = "Android",
    val osVersion: String = "",
    val deviceType: String = "Mobile",
    val screenWidth: Int = 0,
    val screenHeight: Int = 0,
    val appVersion: String = "",
    val appBuild: String = "",
    val deviceModel: String = "",
    val locale: String = "",
)

class ReapDeepError(
    message: String,
    val statusCode: Int? = null,
) : Exception(message)

data class ReapDeepOptions(
    val recommenderHost: String? = null,
    val flushAt: Int = 20,
    val flushIntervalMs: Long = 30_000,
    val maxBatchSize: Int = 100,
    val maxQueueSize: Int = 1000,
    val sessionTimeoutMs: Long = 30 * 60 * 1000,
    val maxSessionLengthMs: Long = 24 * 60 * 60 * 1000,
    val deviceInfo: DeviceInfo = DeviceInfo(),
    val onError: ((ReapDeepError) -> Unit)? = null,
) {
    init {
        require(flushAt > 0)
        require(flushIntervalMs > 0)
        require(maxBatchSize > 0)
        require(maxQueueSize > 0)
        require(sessionTimeoutMs > 0)
        require(maxSessionLengthMs > 0)
    }
}

sealed class FlagValue {
    object True : FlagValue()
    object False : FlagValue()
    data class Variant(val value: String) : FlagValue()

    val isEnabled: Boolean
        get() = this != False

    val exposureValue: Any
        get() = when (this) {
            True -> true
            False -> false
            is Variant -> value
        }

    companion object {
        fun fromJson(value: Any?): FlagValue? = when (value) {
            is Boolean -> if (value) True else False
            is String -> Variant(value)
            else -> null
        }
    }
}

data class RecommendationContext(
    val model: String,
    val placement: String,
    val sourceItemId: String? = null,
)

data class RecommendOptions(
    val model: String = "popular",
    val itemId: String? = null,
    val category: String? = null,
    val limit: Int? = null,
    val maxPerCategory: Int? = null,
    val fallback: String? = null,
    val distinctId: String? = null,
    val expires: Long? = null,
    val signature: String? = null,
)

data class RecommendationItem(
    val itemId: String,
    val title: String,
    val category: String,
    val price: Double?,
    val currency: String,
    val url: String,
    val imageUrl: String,
    val score: Double,
    val source: String,
    val reason: String? = null,
)

internal data class QueuedEvent(
    val event: String,
    val distinctId: String,
    val eventId: String,
    val timestamp: String,
    val properties: JSONObject,
) {
    fun toJson(): JSONObject = JSONObject()
        .put("event", event)
        .put("distinct_id", distinctId)
        .put("event_id", eventId)
        .put("timestamp", timestamp)
        .put("properties", properties)

    companion object {
        fun fromJson(value: JSONObject): QueuedEvent? {
            val event = value.optString("event")
            val distinctId = value.optString("distinct_id")
            val eventId = value.optString("event_id")
            val timestamp = value.optString("timestamp")
            val properties = value.optJSONObject("properties") ?: return null
            if (event.isEmpty() || distinctId.isEmpty() || eventId.isEmpty() || timestamp.isEmpty()) return null
            return QueuedEvent(event, distinctId, eventId, timestamp, properties)
        }
    }
}
