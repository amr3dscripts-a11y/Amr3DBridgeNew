package com.amr3d.stick

import android.content.SharedPreferences
import org.json.JSONObject

/** Named control layouts ("User 1", or any name the player types), stored as JSON in SharedPreferences. */
class LayoutStore(private val prefs: SharedPreferences) {

    private fun load(): JSONObject =
        try {
            JSONObject(prefs.getString(KEY_LAYOUTS, "{}") ?: "{}")
        } catch (_: Exception) {
            JSONObject()
        }

    /** Saved layout names in the order they were first saved. */
    fun names(): List<String> = load().keys().asSequence().toList()

    fun get(name: String): String? {
        val o = load()
        return if (o.has(name)) o.getString(name) else null
    }

    fun put(name: String, layout: String) {
        val o = load()
        o.put(name, layout)
        prefs.edit().putString(KEY_LAYOUTS, o.toString()).apply()
    }

    fun remove(name: String) {
        val o = load()
        o.remove(name)
        prefs.edit().putString(KEY_LAYOUTS, o.toString()).apply()
    }

    /** The layout in use; null = the built-in default positions. */
    var active: String?
        get() = prefs.getString(KEY_ACTIVE, null)
        set(value) {
            val e = prefs.edit()
            if (value == null) e.remove(KEY_ACTIVE) else e.putString(KEY_ACTIVE, value)
            e.apply()
        }

    private companion object {
        const val KEY_LAYOUTS = "layouts"
        const val KEY_ACTIVE = "layout_active"
    }
}
