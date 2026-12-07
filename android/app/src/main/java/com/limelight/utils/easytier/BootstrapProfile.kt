package com.limelight.utils.easytier

import android.content.Context
import com.limelight.LimeLog
import com.limelight.nvstream.http.AutomaticHostPairing
import org.json.JSONObject

/** Optional, build-supplied profile. Existing user settings always take precedence. */
internal object BootstrapProfile {
    private const val PREFERENCES = "easytier_preferences"
    private const val CONFIG = "toml_config_string"
    private const val ASSET = "remote-bootstrap.json"

    fun shouldInstall(existing: String?, config: String?): Boolean =
        existing.isNullOrBlank() && !config.isNullOrBlank()

    fun installIfMissing(context: Context): Boolean {
        val prefs = context.getSharedPreferences(PREFERENCES, Context.MODE_PRIVATE)
        if (!prefs.getString(CONFIG, null).isNullOrBlank()) return false
        return try {
            val raw = context.assets.open(ASSET).bufferedReader(Charsets.UTF_8).use { it.readText() }
            val data = JSONObject(raw)
            val config = data.optString("networkConfig", "")
            val parsed = EasyTierTomlCodec.parseConfig(config)
            if (!shouldInstall(prefs.getString(CONFIG, null), config) ||
                parsed.networkName.isBlank() || parsed.peers.isBlank()) return false
            prefs.edit()
                .putString(CONFIG, config)
                .putString(AutomaticHostPairing.USERNAME, data.optString("pairUsername", ""))
                .putString(AutomaticHostPairing.PASSWORD, data.optString("pairPassword", ""))
                .apply()
            true
        } catch (e: java.io.FileNotFoundException) {
            false
        } catch (e: Exception) {
            LimeLog.warning("Unable to read bundled network profile: ${e.javaClass.simpleName}")
            false
        }
    }
}
