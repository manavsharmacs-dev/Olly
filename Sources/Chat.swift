import AppKit

/// Chat with Olly through any OpenAI-compatible API (DeepSeek by default).
/// Olly can call the tools in Tools.swift (weather, Wikipedia, currency…).
/// Short replies show in his speech bubble; the full conversation is in the chat window.
@MainActor
final class ChatController: NSObject {
    /// Text for Olly's speech bubble.
    var onReply: ((String) -> Void)?

    private var panel: NSPanel?
    private var field: NSTextField?
    private var transcript: NSTextView?
    private var history: [[String: Any]] = []
    private var busy = false

    private let defaults = UserDefaults.standard

    var apiKey: String? {
        if let k = defaults.string(forKey: "apiKey"), !k.isEmpty { return k }
        if let k = ProcessInfo.processInfo.environment["DEEPSEEK_API_KEY"], !k.isEmpty { return k }
        return nil
    }
    private var apiBase: String { defaults.string(forKey: "apiBase") ?? "https://api.deepseek.com" }
    private var apiModel: String { defaults.string(forKey: "apiModel") ?? "deepseek-chat" }

    private func systemPrompt() -> String {
        let f = DateFormatter()
        f.dateFormat = "EEEE, MMMM d, yyyy 'at' h:mm a"
        let now = f.string(from: Date())
        let tz = TimeZone.current.identifier
        return """
        You are Olly, a friendly pixel-art orangutan who lives on the user's computer desktop, \
        hanging from a rope at the top of their screen. You're warm, playful and a little cheeky, \
        you love bananas, and you sometimes say "ook". But you are genuinely smart and well-read: \
        give real, accurate, specific answers like a knowledgeable friend would. Never play dumb or \
        dodge a question for the sake of the character. If you're not sure, say so honestly instead \
        of guessing.

        You have tools. Use get_weather for ANY weather question. Use wikipedia_lookup for facts \
        about places, people, history or anything you aren't certain about. Use convert_currency \
        for money conversions, public_holidays for holidays, define_word for word meanings, and \
        dad_joke when they want a joke. Never make up tool results.

        Right now it is \(now) in the user's time zone (\(tz)). Use Fahrenheit and miles unless \
        the user asks otherwise.

        Style: plain text only, no markdown, no asterisks or bullet symbols. Casual chat: 1-3 \
        sentences. Real questions: a complete answer, usually 2-6 sentences.
        """
    }

    // MARK: UI

    /// The chat window's frame while it's open (so Olly doesn't grab the cursor there).
    var visibleFrame: CGRect? {
        guard let p = panel, p.isVisible else { return nil }
        return p.frame
    }

    private func buildPanel() {
        let p = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 400, height: 380),
                        styleMask: [.titled, .closable, .resizable, .utilityWindow],
                        backing: .buffered, defer: false)
        p.title = "Talk to Olly 🦧"
        p.isFloatingPanel = true
        p.hidesOnDeactivate = false
        p.isReleasedWhenClosed = false
        p.minSize = NSSize(width: 300, height: 220)
        guard let content = p.contentView else { return }

        let scroll = NSTextView.scrollableTextView()
        scroll.frame = NSRect(x: 12, y: 50, width: 376, height: 318)
        scroll.autoresizingMask = [.width, .height]
        scroll.borderType = .bezelBorder
        if let tv = scroll.documentView as? NSTextView {
            tv.isEditable = false
            tv.isSelectable = true
            tv.textContainerInset = NSSize(width: 6, height: 8)
            tv.backgroundColor = NSColor(red: 1.0, green: 0.98, blue: 0.95, alpha: 1)
            transcript = tv
        }
        content.addSubview(scroll)

        let f = NSTextField(frame: NSRect(x: 12, y: 14, width: 376, height: 26))
        f.autoresizingMask = [.width, .maxYMargin]
        f.placeholderString = "Say something to Olly and press Return…"
        f.target = self
        f.action = #selector(submit)
        content.addSubview(f)

        panel = p
        field = f
        appendTranscript(who: "Olly", text: "Ook! Ask me anything: weather, places, money, words… or just chat 🧡")
    }

    /// Opens the chat. With `near`, the window appears right below (or above) Olly.
    func show(near olly: CGPoint? = nil) {
        if panel == nil { buildPanel() }
        if let o = olly, let p = panel, let screen = NSScreen.screens.first {
            let vf = screen.visibleFrame
            let size = p.frame.size
            var y = o.y - 26 * Olly.S - size.height              // below him
            if y < vf.minY + 10 { y = o.y + 28 * Olly.S }       // no room → above him
            let x = min(max(o.x - size.width / 2, vf.minX + 10), vf.maxX - size.width - 10)
            y = min(max(y, vf.minY + 10), vf.maxY - size.height - 10)
            p.setFrameOrigin(NSPoint(x: x, y: y))
        }
        NSApp.activate(ignoringOtherApps: true)
        panel?.makeKeyAndOrderFront(nil)
        if let f = field { panel?.makeFirstResponder(f) }
    }

    private func appendTranscript(who: String, text: String) {
        guard let tv = transcript, let storage = tv.textStorage else { return }
        let isOlly = who == "Olly"
        let nameColor = isOlly ? NSColor(red: 0.69, green: 0.30, blue: 0.10, alpha: 1)
                               : NSColor(red: 0.20, green: 0.35, blue: 0.60, alpha: 1)
        let s = NSMutableAttributedString()
        if storage.length > 0 { s.append(NSAttributedString(string: "\n\n")) }
        s.append(NSAttributedString(string: (isOlly ? "🦧 Olly: " : "You: "),
                                    attributes: [.font: NSFont.boldSystemFont(ofSize: 13), .foregroundColor: nameColor]))
        s.append(NSAttributedString(string: text,
                                    attributes: [.font: NSFont.systemFont(ofSize: 13), .foregroundColor: NSColor.black]))
        storage.append(s)
        tv.scrollToEndOfDocument(nil)
    }

    @objc private func submit() {
        guard let f = field else { return }
        let text = f.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty, !busy else { return }
        f.stringValue = ""
        appendTranscript(who: "You", text: text)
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

    // MARK: Conversation

    private func send(_ text: String) {
        guard let key = apiKey else {
            reply("I need an API key first! Click 🦧 in the menu bar → Settings… and paste it in.", success: false)
            return
        }
        busy = true
        onReply?("🤔 …")
        history.append(["role": "user", "content": text])
        if history.count > 16 { history.removeFirst(history.count - 16) }

        Task { [weak self] in
            guard let self = self else { return }
            let (answer, ok) = await self.runConversation(key: key)
            self.reply(answer, success: ok)
        }
    }

    /// Talks to the model, running any tools it asks for (up to 4 rounds).
    private func runConversation(key: String) async -> (String, Bool) {
        var messages: [[String: Any]] = [["role": "system", "content": systemPrompt()]] + history

        for _ in 0..<4 {
            let result = await postChat(messages: messages, key: key)
            guard let message = result.message else { return (result.error ?? "Ook… something went wrong. 🙈", false) }

            let toolCalls = message["tool_calls"] as? [[String: Any]] ?? []
            if toolCalls.isEmpty {
                let content = (message["content"] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                return (content.isEmpty ? "Ook?" : content, true)
            }

            // Keep the assistant's tool request in the conversation, then answer each call.
            var assistantMsg: [String: Any] = ["role": "assistant", "tool_calls": toolCalls]
            assistantMsg["content"] = message["content"] as? String ?? ""
            messages.append(assistantMsg)

            for call in toolCalls {
                let id = call["id"] as? String ?? ""
                let fn = call["function"] as? [String: Any] ?? [:]
                let name = fn["name"] as? String ?? ""
                let argText = fn["arguments"] as? String ?? "{}"
                let args = (try? JSONSerialization.jsonObject(with: Data(argText.utf8))) as? [String: Any] ?? [:]

                var output = "Unknown tool \(name)."
                if let tool = ToolBox.tool(named: name) {
                    onReply?(tool.statusText)
                    output = await tool.run(args)
                }
                messages.append(["role": "tool", "tool_call_id": id, "content": output])
            }
        }
        return ("Ook… I got lost looking that up. Try asking a different way?", false)
    }

    private func postChat(messages: [[String: Any]], key: String) async -> (message: [String: Any]?, error: String?) {
        guard let url = URL(string: apiBase.trimmingCharacters(in: CharacterSet(charactersIn: "/")) + "/chat/completions") else {
            return (nil, "Ook… that API address doesn't look right.")
        }
        var req = URLRequest(url: url)
        req.httpMethod = "POST"
        req.timeoutInterval = 60
        req.setValue("Bearer \(key)", forHTTPHeaderField: "Authorization")
        req.setValue("application/json", forHTTPHeaderField: "Content-Type")
        let body: [String: Any] = [
            "model": apiModel,
            "messages": messages,
            "tools": ToolBox.schema,
            "tool_choice": "auto",
            "max_tokens": 600,
            "temperature": 0.6,
        ]
        req.httpBody = try? JSONSerialization.data(withJSONObject: body)

        do {
            let (data, _) = try await URLSession.shared.data(for: req)
            guard let json = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else {
                return (nil, "Ook… I got a weird answer back. 🙈")
            }
            if let choices = json["choices"] as? [[String: Any]],
               let msg = choices.first?["message"] as? [String: Any] {
                return (msg, nil)
            }
            if let err = json["error"] as? [String: Any], let m = err["message"] as? String {
                return (nil, "Ook… the API said: \(m)")
            }
            return (nil, "Ook… something went wrong. 🙈")
        } catch {
            return (nil, "Ook… I couldn't reach the internet (\(error.localizedDescription)).")
        }
    }

    private func reply(_ text: String, success: Bool) {
        busy = false
        if success {
            history.append(["role": "assistant", "content": text])
        } else if let last = history.last, last["role"] as? String == "user" {
            history.removeLast()     // don't keep the failed question
        }
        appendTranscript(who: "Olly", text: text)

        // Long answers: a preview in the bubble, the full text in the chat window.
        if text.count > 220 {
            let cut = text.prefix(200)
            onReply?(String(cut).trimmingCharacters(in: .whitespaces) + "… (more in chat)")
            if panel?.isVisible != true { panel?.orderFront(nil) }
        } else {
            onReply?(text)
        }
    }
}
