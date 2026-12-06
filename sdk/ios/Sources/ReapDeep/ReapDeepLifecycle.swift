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
            var task = UIBackgroundTaskIdentifier.invalid
            task = UIApplication.shared.beginBackgroundTask(withName: "ReapDeepFlush") {
                if task != .invalid {
                    UIApplication.shared.endBackgroundTask(task)
                    task = .invalid
                }
            }
            client.flush { _ in
                DispatchQueue.main.async {
                    if task != .invalid {
                        UIApplication.shared.endBackgroundTask(task)
                        task = .invalid
                    }
                }
            }
        }
    }
}
#endif
