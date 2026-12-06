package com.reapdeep

import org.json.JSONArray
import org.json.JSONObject
import java.nio.charset.StandardCharsets

internal object Json {
    fun objectOf(values: Map<String, Any?>): JSONObject {
        val result = JSONObject()
        for ((key, value) in values) result.put(key, valueOf(value))
        return result
    }

    fun valueOf(value: Any?): Any = when (value) {
        null -> JSONObject.NULL
        is JSONObject -> value
        is JSONArray -> value
        is Map<*, *> -> {
            val result = JSONObject()
            for ((key, item) in value) result.put(key.toString(), valueOf(item))
            result
        }
        is Iterable<*> -> {
            val result = JSONArray()
            for (item in value) result.put(valueOf(item))
            result
        }
        is Array<*> -> {
            val result = JSONArray()
            for (item in value) result.put(valueOf(item))
            result
        }
        is Boolean, is String -> value
        is Number -> if (value.toDouble().isFinite()) value else JSONObject.NULL
        else -> value.toString()
    }

    fun copy(source: JSONObject): JSONObject = JSONObject(source.toString())

    fun mergeInto(target: JSONObject, source: JSONObject) {
        val keys = source.keys()
        while (keys.hasNext()) {
            val key = keys.next()
            target.put(key, source.get(key))
        }
    }

    fun scalarObject(source: JSONObject): JSONObject {
        val result = JSONObject()
        val keys = source.keys()
        while (keys.hasNext()) {
            val key = keys.next()
            val value = source.get(key)
            if (value is String || value is Boolean || value is Number) result.put(key, value)
        }
        return result
    }

    fun string(source: JSONObject): String = source.toString()

    fun utf8Length(value: String): Int = value.toByteArray(StandardCharsets.UTF_8).size

    fun size(source: JSONObject): Int = utf8Length(source.toString())
}
