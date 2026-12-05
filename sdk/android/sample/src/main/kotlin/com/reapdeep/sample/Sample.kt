package com.reapdeep.sample

import com.reapdeep.DeviceInfo
import com.reapdeep.FlagValue
import com.reapdeep.ReapDeep
import com.reapdeep.ReapDeepOptions
import org.json.JSONObject
import kotlin.system.exitProcess

fun main() {
    val apiKey = System.getenv("REAPDEEP_API_KEY")
    val host = System.getenv("REAPDEEP_HOST")
    val recommenderHost = System.getenv("REAPDEEP_RECOMMENDER_HOST")
    val tag = System.getenv("REAPDEEP_TAG")
    val flagKey = System.getenv("REAPDEEP_FLAG_KEY")
    if (apiKey.isNullOrEmpty() || host.isNullOrEmpty() || recommenderHost.isNullOrEmpty() ||
        tag.isNullOrEmpty() || flagKey.isNullOrEmpty()
    ) {
        System.err.println("missing REAPDEEP_API_KEY, REAPDEEP_HOST, REAPDEEP_RECOMMENDER_HOST, REAPDEEP_TAG or REAPDEEP_FLAG_KEY")
        exitProcess(2)
    }

    val device = DeviceInfo(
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
    val client = ReapDeep(
        apiKey = apiKey,
        host = host,
        options = ReapDeepOptions(recommenderHost = recommenderHost, deviceInfo = device),
    )

    for (index in 1..5) {
        client.capture("mobile_e2e_$index", mapOf("tag" to tag, "amount" to index))
    }
    client.identify(
        "mobile-$tag",
        setProperties = mapOf("tag" to tag),
        setOnceProperties = mapOf("first_seen" to "2026-01-01"),
    )
    client.setPersonProperties(set = mapOf("plan" to "pro"))
    client.group("company", "acme-$tag", mapOf("tag" to tag))
    client.screen("Home", mapOf("tag" to tag))

    try {
        client.loadFlags(mapOf("plan" to "pro"))
        val flag = client.getFlag(flagKey)
        client.isEnabled(flagKey)
        client.flush()
        val summary = JSONObject()
            .put("tag", tag)
            .put("lib", ReapDeep.LIB)
            .put(
                "flag",
                when (flag) {
                    FlagValue.True -> true
                    FlagValue.False -> false
                    is FlagValue.Variant -> flag.value
                    null -> JSONObject.NULL
                },
            )
        println(summary)
        client.close()
    } catch (error: Exception) {
        System.err.println("sample failed: ${error.message}")
        exitProcess(1)
    }
}
