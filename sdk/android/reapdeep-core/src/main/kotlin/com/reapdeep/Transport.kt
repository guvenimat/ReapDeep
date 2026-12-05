package com.reapdeep

import java.io.ByteArrayOutputStream
import java.net.HttpURLConnection
import java.net.URL

data class TransportRequest(
    val url: String,
    val method: String = "POST",
    val headers: Map<String, String> = emptyMap(),
    val body: ByteArray? = null,
)

data class TransportResponse(
    val statusCode: Int,
    val headers: Map<String, String> = emptyMap(),
    val body: ByteArray = ByteArray(0),
)

interface HttpTransport {
    fun send(request: TransportRequest): TransportResponse
}

class HttpURLConnectionTransport(
    private val connectTimeoutMs: Int = 30_000,
    private val readTimeoutMs: Int = 30_000,
) : HttpTransport {
    override fun send(request: TransportRequest): TransportResponse {
        val connection = URL(request.url).openConnection() as HttpURLConnection
        try {
            connection.requestMethod = request.method
            connection.connectTimeout = connectTimeoutMs
            connection.readTimeout = readTimeoutMs
            connection.useCaches = false
            connection.instanceFollowRedirects = false
            for ((name, value) in request.headers) connection.setRequestProperty(name, value)
            if (request.body != null) {
                connection.doOutput = true
                connection.setFixedLengthStreamingMode(request.body.size)
                connection.outputStream.use { it.write(request.body) }
            }
            val status = connection.responseCode
            val headers = mutableMapOf<String, String>()
            for ((name, values) in connection.headerFields) {
                if (name != null) headers[name.lowercase()] = values.joinToString(", ")
            }
            val stream = if (status >= 400) connection.errorStream else connection.inputStream
            val body = stream?.use {
                val output = ByteArrayOutputStream()
                it.copyTo(output)
                output.toByteArray()
            } ?: ByteArray(0)
            return TransportResponse(status, headers, body)
        } finally {
            connection.disconnect()
        }
    }
}
