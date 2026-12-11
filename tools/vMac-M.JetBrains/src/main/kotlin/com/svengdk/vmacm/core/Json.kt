// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

package com.svengdk.vmacm.core

import com.google.gson.JsonArray
import com.google.gson.JsonElement
import com.google.gson.JsonObject
import com.google.gson.JsonParseException
import com.google.gson.JsonParser

/**
 * What vmacmctl prints with -j, read leniently: a tool of another version may add or drop a
 * field, and the plugin goes on with what is there.
 */
object Json {
    /** The JSON of [text], or null where it is none. */
    fun parse(text: String?): JsonElement? {
        if (text.isNullOrBlank())
            return null
        return try {
            JsonParser.parseString(text.trim())
        } catch (_: JsonParseException) {
            null
        } catch (_: IllegalStateException) {
            null
        }
    }

    /** The objects of a JSON list; none where [text] is no list. */
    fun objects(text: String?): List<JsonObject> {
        val root = parse(text) as? JsonArray ?: return emptyList()
        return root.filterIsInstance<JsonObject>()
    }

    /** The strings of a JSON list. */
    fun strings(text: String?): List<String> {
        val root = parse(text) as? JsonArray ?: return emptyList()
        return root.mapNotNull { it.text() }
    }

    /**
     * The last line of [output] that is a JSON object: commands such as xcode-archive print their
     * progress first and their result as one line at the end.
     */
    fun lastObject(output: String?): JsonObject? {
        if (output == null)
            return null
        (parse(output) as? JsonObject)?.let { return it }
        for (line in output.lines().asReversed()) {
            val trimmed = line.trim()
            if (trimmed.startsWith("{"))
                (parse(trimmed) as? JsonObject)?.let { return it }
        }
        return null
    }
}

/** A value as text: strings as they are, numbers and booleans as JSON writes them; null for null, lists and objects. */
fun JsonElement?.text(): String? {
    if (this == null || !isJsonPrimitive)
        return null
    return asJsonPrimitive.asString
}

/** A field by its name, whatever its case: the tools write "Id" in one file and "id" in another. */
fun JsonObject.field(name: String): JsonElement? {
    get(name)?.let { return if (it.isJsonNull) null else it }
    for ((key, value) in entrySet())
        if (key.equals(name, ignoreCase = true))
            return if (value.isJsonNull) null else value
    return null
}

fun JsonObject.str(name: String): String? = field(name).text()

fun JsonObject.int(name: String, default: Int = 0): Int {
    val v = field(name) ?: return default
    if (!v.isJsonPrimitive)
        return default
    return try {
        v.asJsonPrimitive.asDouble.toInt()
    } catch (_: NumberFormatException) {
        default
    }
}

fun JsonObject.double(name: String, default: Double = 0.0): Double {
    val v = field(name) ?: return default
    if (!v.isJsonPrimitive)
        return default
    return try {
        v.asJsonPrimitive.asDouble
    } catch (_: NumberFormatException) {
        default
    }
}

fun JsonObject.bool(name: String, default: Boolean = false): Boolean {
    val v = field(name) ?: return default
    if (!v.isJsonPrimitive)
        return default
    val p = v.asJsonPrimitive
    return if (p.isBoolean) p.asBoolean else p.asString.equals("true", ignoreCase = true)
}

fun JsonObject.obj(name: String): JsonObject? = field(name) as? JsonObject

fun JsonObject.list(name: String): List<JsonElement> = (field(name) as? JsonArray)?.toList() ?: emptyList()
