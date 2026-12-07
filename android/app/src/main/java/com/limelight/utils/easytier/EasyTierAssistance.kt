package com.limelight.utils.easytier

import android.content.Context
import java.util.UUID

/** The shared instance exchanges discovery RPC only and has no virtual address. */
internal object EasyTierAssistance {
    const val PREFERENCE = "private_network_assist_toml"
    private val instanceId = UUID.randomUUID()

    fun load(context: Context): String? = context
            .getSharedPreferences("easytier_preferences", Context.MODE_PRIVATE)
            .getString(PREFERENCE, null)?.takeIf { it.isNotBlank() }

    fun build(profile: String) =
            "instance_name = \"Assist\"\ninstance_id = \"$instanceId\"\n" + profile

    fun attach(accountConfig: String) = accountConfig.replace(
            "\n[flags]\n",
            "\n[[peer]]\nuri = \"ring://$instanceId\"\n\n[flags]\n"
    )
}
