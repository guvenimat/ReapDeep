package com.reapdeep

import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.nio.charset.StandardCharsets
import java.nio.file.AtomicMoveNotSupportedException
import java.nio.file.Files
import java.nio.file.StandardCopyOption

internal open class Storage(val directory: File) {
    private val stateFile = File(directory, "state.json")
    private val queueFile = File(directory, "queue.json")

    init {
        directory.mkdirs()
    }

    fun loadState(): State? {
        if (!stateFile.isFile) return null
        return try {
            State.fromJson(JSONObject(stateFile.readText(StandardCharsets.UTF_8)))
        } catch (_: Exception) {
            null
        }
    }

    open fun saveStateJson(value: String) {
        write(stateFile, value)
    }

    fun loadQueue(): List<QueuedEvent> {
        if (!queueFile.isFile) return emptyList()
        return try {
            val array = JSONArray(queueFile.readText(StandardCharsets.UTF_8))
            val result = ArrayList<QueuedEvent>(array.length())
            for (index in 0 until array.length()) {
                array.optJSONObject(index)?.let { QueuedEvent.fromJson(it)?.let(result::add) }
            }
            result
        } catch (_: Exception) {
            emptyList()
        }
    }

    open fun saveQueue(events: List<QueuedEvent>) {
        val array = JSONArray()
        for (event in events) array.put(event.toJson())
        write(queueFile, array.toString())
    }

    private fun write(target: File, value: String) {
        val temporary = File(directory, "${target.name}.${System.nanoTime()}.tmp")
        try {
            temporary.writeText(value, StandardCharsets.UTF_8)
            try {
                Files.move(
                    temporary.toPath(),
                    target.toPath(),
                    StandardCopyOption.REPLACE_EXISTING,
                    StandardCopyOption.ATOMIC_MOVE,
                )
            } catch (_: AtomicMoveNotSupportedException) {
                Files.move(temporary.toPath(), target.toPath(), StandardCopyOption.REPLACE_EXISTING)
            }
        } catch (_: Exception) {
            temporary.delete()
        }
    }
}
