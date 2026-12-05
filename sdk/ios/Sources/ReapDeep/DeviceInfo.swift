import Foundation

#if canImport(UIKit)
import UIKit
#endif

public struct DeviceInfo: Equatable, Sendable {
    public var os: String
    public var osVersion: String
    public var deviceType: String
    public var screenWidth: Int
    public var screenHeight: Int
    public var appVersion: String
    public var appBuild: String
    public var deviceModel: String
    public var locale: String

    public init(
        os: String,
        osVersion: String,
        deviceType: String,
        screenWidth: Int,
        screenHeight: Int,
        appVersion: String,
        appBuild: String,
        deviceModel: String,
        locale: String
    ) {
        self.os = os
        self.osVersion = osVersion
        self.deviceType = deviceType
        self.screenWidth = screenWidth
        self.screenHeight = screenHeight
        self.appVersion = appVersion
        self.appBuild = appBuild
        self.deviceModel = deviceModel
        self.locale = locale
    }

    public static var current: DeviceInfo {
        #if canImport(UIKit)
        let device = UIDevice.current
        let bundle = Bundle.main
        let version = bundle.infoDictionary?["CFBundleShortVersionString"] as? String ?? ""
        let build = bundle.infoDictionary?["CFBundleVersion"] as? String ?? ""
        let screen = UIScreen.main.bounds
        let type = device.userInterfaceIdiom == .pad ? "Tablet" : "Mobile"
        return DeviceInfo(
            os: "iOS",
            osVersion: device.systemVersion,
            deviceType: type,
            screenWidth: Int(screen.width.rounded()),
            screenHeight: Int(screen.height.rounded()),
            appVersion: version,
            appBuild: build,
            deviceModel: device.model,
            locale: Locale.current.identifier
        )
        #elseif os(macOS)
        let bundle = Bundle.main
        return DeviceInfo(
            os: "macOS",
            osVersion: ProcessInfo.processInfo.operatingSystemVersionString,
            deviceType: "Desktop",
            screenWidth: 0,
            screenHeight: 0,
            appVersion: bundle.infoDictionary?["CFBundleShortVersionString"] as? String ?? "",
            appBuild: bundle.infoDictionary?["CFBundleVersion"] as? String ?? "",
            deviceModel: "Mac",
            locale: Locale.current.identifier
        )
        #else
        return DeviceInfo(
            os: "Linux",
            osVersion: "",
            deviceType: "Desktop",
            screenWidth: 0,
            screenHeight: 0,
            appVersion: "",
            appBuild: "",
            deviceModel: "",
            locale: Locale.current.identifier
        )
        #endif
    }
}
