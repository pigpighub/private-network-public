package com.limelight.utils.easytier

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import com.limelight.R

/** Keeps the user-started peer network alive while the activity is not visible. */
class EasyTierNetworkService : Service() {
    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            getSystemService(NotificationManager::class.java).createNotificationChannel(
                NotificationChannel(CHANNEL, getString(R.string.easytier_service_channel), NotificationManager.IMPORTANCE_LOW)
            )
        }
        val notification = NotificationCompat.Builder(this, CHANNEL)
            .setSmallIcon(R.drawable.ic_play)
            .setContentTitle(getString(R.string.easytier_service_title))
            .setContentText(getString(R.string.easytier_service_description))
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setPriority(NotificationCompat.PRIORITY_LOW)
            .build()
        val type = if (Build.VERSION.SDK_INT >= 34) ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE else 0
        ServiceCompat.startForeground(this, NOTIFICATION_ID, notification, type)
        if (!EasyTierRuntime.restore(this)) {
            stopSelf()
            return START_NOT_STICKY
        }
        return START_STICKY
    }

    override fun onDestroy() {
        EasyTierRuntime.stop()
        super.onDestroy()
    }

    companion object {
        private const val CHANNEL = "easytier_network"
        private const val NOTIFICATION_ID = 2094
        fun start(context: Context) = ContextCompat.startForegroundService(
            context, Intent(context, EasyTierNetworkService::class.java)
        )
        fun stop(context: Context) {
            context.stopService(Intent(context, EasyTierNetworkService::class.java))
            EasyTierRuntime.stop()
        }
    }
}
