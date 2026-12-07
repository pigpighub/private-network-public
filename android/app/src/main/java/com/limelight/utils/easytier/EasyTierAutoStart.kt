package com.limelight.utils.easytier

/** Start the user's saved network, leaving a fresh installation unconfigured. */
internal object EasyTierAutoStart {
    fun shouldStart(savedConfig: String?): Boolean = !savedConfig.isNullOrBlank()
}
