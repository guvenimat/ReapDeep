import Foundation

final class Storage {
    let directory: URL
    private let stateURL: URL
    private let queueURL: URL

    init(directory: URL) throws {
        self.directory = directory
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        self.stateURL = directory.appendingPathComponent("state.json")
        self.queueURL = directory.appendingPathComponent("queue.json")
    }

    func loadState() -> State? {
        guard let data = try? Data(contentsOf: stateURL) else { return nil }
        return try? JSONDecoder().decode(State.self, from: data)
    }

    func saveState(_ state: State) {
        guard let data = try? JSONEncoder().encode(state) else { return }
        try? data.write(to: stateURL, options: .atomic)
    }

    func loadQueue() -> [QueuedEvent] {
        guard let data = try? Data(contentsOf: queueURL) else { return [] }
        return (try? JSONDecoder().decode([QueuedEvent].self, from: data)) ?? []
    }

    func saveQueue(_ events: [QueuedEvent]) {
        guard let data = try? JSONEncoder().encode(events) else { return }
        try? data.write(to: queueURL, options: .atomic)
    }
}
