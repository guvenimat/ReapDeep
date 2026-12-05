#if canImport(UIKit)
import UIKit

public enum ReapDeepLifecycle {
    @discardableResult
    public static func observe(_ client: ReapDeep) -> NSObjectProtocol {
        NotificationCenter.default.addObserver(
            forName: UIApplication.didEnterBackgroundNotification,
            object: nil,
            queue: .main
        ) { _ in
            let task = UIApplication.shared.beginBackgroundTask(withName: "ReapDeepFlush") {
                UIApplication.shared.endBackgroundTask(UIBackgroundTaskIdentifier.invalid)
            }
            client.flush { _ in
                if task != .invalid {
                    UIApplication.shared.endBackgroundTask(task)
                }
            }
        }
    }
}
#endif
