import AppKit

/// Chat with Olly through any OpenAI-compatible API (DeepSeek by default,
/// same as Quacky). Replies show up in Olly's speech bubble.
///
/// Settings live in UserDefaults (domain com.manavsharma.olly):
///   apiKey   – set from the menu bar: 🦧 → Set API Key…
///   apiBase  – default https://api.deepseek.com
///   apiModel – default deepseek-chat
/// e.g.  defaults write com.manavsharma.olly apiModel deepseek-chat
@MainActor
final class ChatController: NSObject {
    var onReply: ((String) -> Void)?

    private var panel: NSPanel?
    private var field: NSTextField?
    private var history: [[String: String]] = []
    private var busy = false

    private static let systemPrompt = """
    You are Olly, a cute, playful baby orangutan who lives on the user's Mac desktop. \
    You hang from a rope at the top of their screen, love bananas, and sometimes say "ook". \
    You are warm, cheeky and helpful. Keep every reply short: 1-3 sentences, it has to fit \
    in a small speech bubble. No markdown.
    """

    private let defaults = UserDefaults.standard

    var apiKey: String? {
        if let k = defaults.string(forKey: "apiKey"), !k.isEmpty { return k }
        if let k = ProcessInfo.processInfo.environment["DEEPSEEK_API_KEY"], !k.isEmpty { return k }
        return nil
    }
    private var apiBase: String { defaults.string(forKey: "apiBase") ?? "https://api.deepseek.com" }
    private var apiModel: String { defaults.string(forKey: "apiModel") ?? "deepseek-chat" }

    // MARK: UI

    func show() {
        if panel == nil {
            let p = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 380, height: 60),
                            styleMask: [.titled, .closable, .utilityWindow],
                            backing: .buffered, defer: false)
            p.title = "Talk to Olly 🦧"
            p.isFloatingPanel = true
            p.hidesOnDeactivate = false
            p.isReleasedWhenClosed = false
            let f = NSTextField(frame: NSRect(x: 12, y: 17, width: 356, height: 26))
            f.placeholderString = "Say something to Olly and press Return…"
            f.target = self
            f.action = #selector(submit)
            p.contentView?.addSubview(f)
            p.center()
            panel = p
            field = f
        }
        NSApp.activate(ignoringOtherApps: true)
        panel?.makeKeyAndOrderFront(nil)
        if let f = field { panel?.makeFirstResponder(f) }
    }

    @objc private func submit() {
        guard let f = field else { return }
        let text = f.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty, !busy else { return }
        f.stringValue = ""
        send(text)
    }

    func promptForKey() {
        let alert = NSAlert()
        alert.messageText = "Olly's API key"
        alert.informativeText = "Paste your DeepSeek API key (you can use the same one as Quacky). It's stored only on this Mac."
        let input = NSSecureTextField(frame: NSRect(x: 0, y: 0, width: 320, height: 24))
        input.stringValue = defaults.string(forKey: "apiKey") ?? ""
        alert.accessoryView = input
        alert.addButton(withTitle: "Save")
        alert.addButton(withTitle: "Cancel")
        NSApp.activate(ignoringOtherApps: true)
        alert.window.initialFirstResponder = input
        if alert.runModal() == .alertFirstButtonReturn {
            defaults.set(input.stringValue.trimmingCharacters(in: .whitespacesAndNewlines), forKey: "apiKey")
            onReply?("Ook! Key saved. Talk to me anytime 🧡")
        }
    }

    // MARK: API

    private func send(_ text: String) {
        guard let key = apiKey else {
            onReply?("I need an API key first! Click 🦧 in the menu bar → Set API Key…")
            return
        }
        guard let url = URL(string: apiBase.trimmingCharacters(in: CharacterSet(charactersIn: "/")) + "/chat/completions") else {
            onReply?("Ook… that API address doesn't look right.")
            return
        }
        busy = true
        onReply?("🤔 …")

        history.append(["role": "user", "content": text])
        if history.count > 12 { history.removeFirst(history.count - 12) }
        let messages = [["role": "system", "content": ChatController.systemPrompt]] + history

        var req = URLRequest(url: url)
        req.httpMethod = "POST"
        req.timeoutInterval = 60
        req.setValue("Bearer \(key)", forHTTPHeaderField: "Authorization")
        req.setValue("application/json", forHTTPHeaderField: "Content-Type")
        let body: [String: Any] = ["model": apiModel, "messages": messages, "max_tokens": 200, "temperature": 0.9]
        req.httpBody = try? JSONSerialization.data(withJSONObject: body)

        URLSession.shared.dataTask(with: req) { data, _, error in
            var reply = "Ook… something went wrong. 🙈"
            var ok = false
            if let data = data,
               let json = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] {
                if let choices = json["choices"] as? [[String: Any]],
                   let msg = choices.first?["message"] as? [String: Any],
                   let content = msg["content"] as? String {
                    reply = content.trimmingCharacters(in: .whitespacesAndNewlines)
                    ok = true
                } else if let err = json["error"] as? [String: Any], let m = err["message"] as? String {
                    reply = "Ook… the API said: \(m)"
                }
            } else if let error = error {
                reply = "Ook… I couldn't reach the internet (\(error.localizedDescription))."
            }
            let finalReply = reply
            let success = ok
            DispatchQueue.main.async { [weak self] in
                self?.finish(finalReply, success: success)
            }
        }.resume()
    }

    private func finish(_ reply: String, success: Bool) {
        busy = false
        if success {
            history.append(["role": "assistant", "content": reply])
        } else if !history.isEmpty {
            history.removeLast()     // don't keep the failed question
        }
        onReply?(reply)
    }
}
