import Foundation
import ReapDeep

#if canImport(Glibc)
import Glibc
#elseif canImport(Darwin)
import Darwin
#endif

@main
struct ReapDeepSample {
    static func main() async {
        let env = ProcessInfo.processInfo.environment
        guard
            let apiKey = env["REAPDEEP_API_KEY"], !apiKey.isEmpty,
            let host = env["REAPDEEP_HOST"], !host.isEmpty,
            let recommenderHost = env["REAPDEEP_RECOMMENDER_HOST"], !recommenderHost.isEmpty,
            let tag = env["REAPDEEP_TAG"], !tag.isEmpty,
            let flagKey = env["REAPDEEP_FLAG_KEY"], !flagKey.isEmpty
        else {
            FileHandle.standardError.write(Data("missing REAPDEEP_API_KEY, REAPDEEP_HOST, REAPDEEP_RECOMMENDER_HOST, REAPDEEP_TAG or REAPDEEP_FLAG_KEY\n".utf8))
            exit(2)
        }

        let device = DeviceInfo(
            os: "iOS",
            osVersion: "17.5",
            deviceType: "Mobile",
            screenWidth: 390,
            screenHeight: 844,
            appVersion: "1.0.0",
            appBuild: "42",
            deviceModel: "iPhone15,2",
            locale: "en_US"
        )
        let client = ReapDeep(
            apiKey: apiKey,
            host: host,
            options: ReapDeepOptions(recommenderHost: recommenderHost, deviceInfo: device)
        )

        for index in 1...5 {
            client.capture("mobile_e2e_\(index)", properties: ["tag": .string(tag), "amount": .int(index)])
        }
        client.identify(
            "mobile-\(tag)",
            setProperties: ["tag": .string(tag)],
            setOnceProperties: ["first_seen": .string("2026-01-01")]
        )
        client.setPersonProperties(set: ["plan": .string("pro")])
        client.group("company", "acme-\(tag)", properties: ["tag": .string(tag)])
        client.screen("Home", properties: ["tag": .string(tag)])

        do {
            _ = try await client.loadFlags(properties: ["plan": .string("pro")])
            let flag = client.getFlag(flagKey)
            _ = client.isEnabled(flagKey)
            await client.flush()
            let summary: [String: JSONValue] = [
                "tag": .string(tag),
                "lib": .string(ReapDeep.lib),
                "flag": flag?.exposureValue ?? .null,
            ]
            let data = try JSONEncoder().encode(summary)
            if let line = String(data: data, encoding: .utf8) {
                print(line)
            }
            client.close()
        } catch {
            FileHandle.standardError.write(Data("sample failed: \(error)\n".utf8))
            exit(1)
        }
    }
}
