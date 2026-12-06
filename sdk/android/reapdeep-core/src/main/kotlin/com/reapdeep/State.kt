package com.reapdeep

import org.json.JSONObject

internal data class State(
    var distinctId: String,
    var anonId: String,
    var sessionId: String,
    var sessionStart: Long,
    var lastActivity: Long,
    var identified: Boolean,
    var superProperties: JSONObject,
    var personProperties: JSONObject,
    var groups: MutableMap<String, String>,
    var optedOut: Boolean,
    var flags: MutableMap<String, FlagValue>,
) {
    fun toJson(): JSONObject {
        val flagObject = JSONObject()
        for ((key, value) in flags) {
            flagObject.put(
                key,
                when (value) {
                    FlagValue.True -> true
                    FlagValue.False -> false
                    is FlagValue.Variant -> value.value
                },
            )
        }
        val groupObject = JSONObject()
        for ((key, value) in groups) groupObject.put(key, value)
        return JSONObject()
            .put("distinctId", distinctId)
            .put("anonId", anonId)
            .put("sessionId", sessionId)
            .put("sessionStart", sessionStart)
            .put("lastActivity", lastActivity)
            .put("identified", identified)
            .put("superProperties", superProperties)
            .put("personProperties", personProperties)
            .put("groups", groupObject)
            .put("optedOut", optedOut)
            .put("flags", flagObject)
    }

    companion object {
        fun new(anonId: String? = null, optedOut: Boolean = false): State {
            val now = System.currentTimeMillis()
            val distinct = UuidV7.generate(now)
            return State(
                distinctId = distinct,
                anonId = anonId ?: distinct,
                sessionId = UuidV7.generate(now),
                sessionStart = now,
                lastActivity = now,
                identified = false,
                superProperties = JSONObject(),
                personProperties = JSONObject(),
                groups = mutableMapOf(),
                optedOut = optedOut,
                flags = mutableMapOf(),
            )
        }

        fun fromJson(value: JSONObject): State {
            val superProperties = value.optJSONObject("superProperties") ?: JSONObject()
            val personProperties = value.optJSONObject("personProperties") ?: JSONObject()
            val groups = mutableMapOf<String, String>()
            value.optJSONObject("groups")?.let { objectValue ->
                val keys = objectValue.keys()
                while (keys.hasNext()) {
                    val key = keys.next()
                    groups[key] = objectValue.optString(key)
                }
            }
            val flags = mutableMapOf<String, FlagValue>()
            value.optJSONObject("flags")?.let { objectValue ->
                val keys = objectValue.keys()
                while (keys.hasNext()) {
                    val key = keys.next()
                    FlagValue.fromJson(objectValue.opt(key))?.let { flags[key] = it }
                }
            }
            val now = System.currentTimeMillis()
            val distinct = value.optString("distinctId").ifEmpty { UuidV7.generate(now) }
            return State(
                distinctId = distinct,
                anonId = value.optString("anonId").ifEmpty { distinct },
                sessionId = value.optString("sessionId").ifEmpty { UuidV7.generate(now) },
                sessionStart = value.optLong("sessionStart", now),
                lastActivity = value.optLong("lastActivity", now),
                identified = value.optBoolean("identified", false),
                superProperties = Json.copy(superProperties),
                personProperties = Json.copy(personProperties),
                groups = groups,
                optedOut = value.optBoolean("optedOut", false),
                flags = flags,
            )
        }
    }
}
