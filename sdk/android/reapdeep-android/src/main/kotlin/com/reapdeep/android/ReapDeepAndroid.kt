package com.reapdeep.android

import android.app.Activity
import android.app.Application
import android.content.Context
import android.os.Build
import android.os.Bundle
import com.reapdeep.DeviceInfo
import com.reapdeep.ReapDeep
import com.reapdeep.ReapDeepOptions
import java.io.File
import java.nio.charset.StandardCharsets
import java.util.Locale

object ReapDeepAndroid {
    @JvmStatic
    @JvmOverloads
    fun setup(
        context: Context,
        apiKey: String,
        host: String,
        options: ReapDeepOptions = ReapDeepOptions(),
    ): ReapDeep {
        val application = context.applicationContext
        val directory = File(File(application.filesDir, "reapdeep"), fnv1a(apiKey))
        val client = ReapDeep(
            apiKey = apiKey,
            host = host,
            options = options.copy(deviceInfo = deviceInfo(application, options.deviceInfo)),
            storageDirectory = directory,
        )
        (application as? Application)?.registerActivityLifecycleCallbacks(BackgroundFlush(client))
        return client
    }

    private fun deviceInfo(context: Context, fallback: DeviceInfo): DeviceInfo {
        val metrics = context.resources.displayMetrics
        val density = if (metrics.density > 0f) metrics.density else 1f
        val packageInfo = context.packageManager.getPackageInfo(context.packageName, 0)
        val versionCode = if (Build.VERSION.SDK_INT >= 28) packageInfo.longVersionCode else packageInfo.versionCode.toLong()
        val tablet = context.resources.configuration.smallestScreenWidthDp >= 600
        return DeviceInfo(
            os = "Android",
            osVersion = Build.VERSION.RELEASE.ifEmpty { Build.VERSION.SDK_INT.toString() },
            deviceType = if (tablet) "Tablet" else "Mobile",
            screenWidth = (metrics.widthPixels / density).toInt(),
            screenHeight = (metrics.heightPixels / density).toInt(),
            appVersion = packageInfo.versionName ?: fallback.appVersion,
            appBuild = versionCode.toString(),
            deviceModel = Build.MODEL ?: fallback.deviceModel,
            locale = Locale.getDefault().toLanguageTag(),
        )
    }

    private fun fnv1a(value: String): String {
        var hash = -3750763034362895579L
        for (byte in value.toByteArray(StandardCharsets.UTF_8)) {
            hash = hash xor (byte.toLong() and 0xff)
            hash *= 1099511628211L
        }
        return java.lang.Long.toHexString(hash)
    }

    private class BackgroundFlush(private val client: ReapDeep) : Application.ActivityLifecycleCallbacks {
        private var started = 0

        override fun onActivityStarted(activity: Activity) {
            started++
        }

        override fun onActivityStopped(activity: Activity) {
            started = maxOf(0, started - 1)
            if (started == 0) client.flushAsync()
        }

        override fun onActivityCreated(activity: Activity, savedInstanceState: Bundle?) {
        }

        override fun onActivityResumed(activity: Activity) {
        }

        override fun onActivityPaused(activity: Activity) {
        }

        override fun onActivitySaveInstanceState(activity: Activity, outState: Bundle) {
        }

        override fun onActivityDestroyed(activity: Activity) {
        }
    }
}
