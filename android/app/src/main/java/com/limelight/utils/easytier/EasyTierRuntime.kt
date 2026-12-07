package com.limelight.utils.easytier

import android.content.Context
import com.easytier.jni.EasyTierManager
import com.easytier.jni.EasyTierJNI
import android.util.Log
import org.json.JSONObject

/** Owns the network independently of the computer-list activity. */
internal object EasyTierRuntime {
    private var configuration: String? = null
    private var assistProfile: String? = null
    var manager: EasyTierManager? = null
        private set

    fun configure(context: Context, config: String): EasyTierManager {
        val nextAssist = EasyTierAssistance.load(context)
        manager?.let { if (configuration == config && assistProfile == nextAssist) return it }
        val wasRunning = manager?.running == true
        manager?.stop()
        configuration = config
        assistProfile = nextAssist
        val network = if (nextAssist != null) EasyTierAssistance.attach(config) else config
        return EasyTierManager(context.applicationContext, "Default", network, noTun = true).also {
            manager = it
            if (wasRunning) start()
        }
    }

    fun start() {
        val current = manager ?: return
        if (current.running) return
        assistProfile?.let { profile ->
            if (EasyTierJNI.runNetworkInstance(EasyTierAssistance.build(profile)) != 0) {
                Log.w("EasyTierRuntime", "Shared discovery instance could not start")
            }
        }
        current.start()
        if (!current.running) EasyTierJNI.stopAllInstances()
    }

    fun restore(context: Context): Boolean {
        val prefs = context.getSharedPreferences("easytier_preferences", Context.MODE_PRIVATE)
        val saved = prefs.getString("toml_config_string", null) ?: return false
        if (!EasyTierAutoStart.shouldStart(saved)) return false
        val mappings = mutableMapOf<String, String>()
        try {
            val json = JSONObject(prefs.getString("local_peer_mappings", "{}") ?: "{}")
            val keys = json.keys()
            while (keys.hasNext()) {
                val peer = keys.next()
                val local = json.optString(peer)
                if (LocalPeerForwarding.validIpv4(peer) && LocalPeerForwarding.validIpv4(local) && local.startsWith("127.")) {
                    mappings[peer] = local
                }
            }
        } catch (_: Exception) { }
        val config = LocalPeerForwarding.appendToConfig(
            EasyTierTomlCodec.build(EasyTierTomlCodec.parseConfig(saved)), mappings
        )
        configure(context, config)
        start()
        return manager?.running == true
    }

    fun addPeerForward(oldConfig: String, newConfig: String, peer: String, local: String): Boolean {
        if (configuration != oldConfig || manager?.running != true) return false
        return try {
            if (EasyTierJNI.addPortForwards("Default", LocalPeerForwarding.rulesJson(peer, local)) == 0) {
                configuration = newConfig
                true
            } else {
                Log.w("EasyTierRuntime", "Could not update forwards: ${EasyTierJNI.getLastError()}")
                false
            }
        } catch (error: Exception) {
            Log.w("EasyTierRuntime", "Could not update forwards", error)
            false
        } catch (error: LinkageError) {
            Log.w("EasyTierRuntime", "Native forward update is unavailable", error)
            false
        }
    }

    fun openLocalForward(protocol: String, localPort: Int, peer: String, peerPort: Int): Boolean {
        require(protocol == "tcp" || protocol == "udp")
        require(localPort in 1..65535 && peerPort in 1..65535 && LocalPeerForwarding.validIpv4(peer))
        val status = manager?.latestNetworkInfoJson ?: return false
        val routes = JSONObject(status).optJSONObject("map")?.optJSONObject("Default")?.optJSONArray("routes")
                ?: return false
        val target = peer.split('.').fold(0) { address, octet -> (address shl 8) or octet.toInt() }
        val online = (0 until routes.length()).any {
            routes.optJSONObject(it)?.optJSONObject("ipv4_addr")?.optJSONObject("address")?.optInt("addr") == target
        }
        if (!online) return false
        val rule = JSONObject().put("proto", protocol).put("bind_addr", "127.0.0.1:$localPort")
                .put("dst_addr", "$peer:$peerPort")
        return EasyTierJNI.addPortForwards("Default", org.json.JSONArray().put(rule).toString()) == 0
    }

    fun stop() {
        manager?.stop()
    }
}
