import AppKit
import ServiceManagement

/// All of Olly's settings, saved in UserDefaults (domain com.manavsharma.olly).
/// Changes apply live.
@MainActor
final class Settings {
    static let shared = Settings()
    private let d = UserDefaults.standard

    /// Called whenever a setting changes.
    var onChange: (() -> Void)?

    private func double(_ key: String, _ def: Double) -> Double { d.object(forKey: key) as? Double ?? def }
    private func bool(_ key: String, _ def: Bool) -> Bool { d.object(forKey: key) as? Bool ?? def }

    /// Screen points per sprite pixel (1.5 = tiny, 4 = big).
    var size: Double {
        get { double("size", 2.0) }
        set { d.set(newValue, forKey: "size"); onChange?() }
    }
    /// 0 = calm and steady, 1 = very swingy.
    var swing: Double {
        get { double("swing", 0.2) }
        set { d.set(newValue, forKey: "swing"); onChange?() }
    }
    /// How often he does things on his own (0.3 = lazy, 2 = hyper).
    var activity: Double {
        get { double("activity", 1.0) }
        set { d.set(newValue, forKey: "activity"); onChange?() }
    }
    /// 0 = quiet, 1 = sometimes, 2 = chatty. (Chat replies always show.)
    var chattiness: Int {
        get { d.object(forKey: "chattiness") as? Int ?? 1 }
        set { d.set(newValue, forKey: "chattiness"); onChange?() }
    }
    /// true = Olly floats above all windows, false = he lives on the desktop behind them.
    var alwaysOnTop: Bool {
        get { bool("alwaysOnTop", true) }
        set { d.set(newValue, forKey: "alwaysOnTop"); onChange?() }
    }
    /// 0 = never, 1 = rarely, 2 = sometimes, 3 = often
    var poopFrequency: Int {
        get { d.object(forKey: "poopFrequency") as? Int ?? 2 }
        set { d.set(newValue, forKey: "poopFrequency"); onChange?() }
    }
    /// While carried, grab things his hands/feet touch.
    var autoGrab: Bool {
        get { bool("autoGrab", true) }
        set { d.set(newValue, forKey: "autoGrab"); onChange?() }
    }
    /// While carried, click on the rope / a file / the Dock to drop him off there.
    var clickToDrop: Bool {
        get { bool("clickToDrop", true) }
        set { d.set(newValue, forKey: "clickToDrop"); onChange?() }
    }

    var launchAtLogin: Bool {
        get { SMAppService.mainApp.status == .enabled }
        set {
            do {
                if newValue { try SMAppService.mainApp.register() } else { try SMAppService.mainApp.unregister() }
            } catch {
                NSLog("Olly: launch at login change failed: \(error)")
            }
            onChange?()
        }
    }

    // Chat (same keys ChatController reads)
    var apiKey: String {
        get { d.string(forKey: "apiKey") ?? "" }
        set { d.set(newValue.trimmingCharacters(in: .whitespacesAndNewlines), forKey: "apiKey") }
    }
    var apiBase: String {
        get { d.string(forKey: "apiBase") ?? "https://api.deepseek.com" }
        set { d.set(newValue.trimmingCharacters(in: .whitespacesAndNewlines), forKey: "apiBase") }
    }
    var apiModel: String {
        get { d.string(forKey: "apiModel") ?? "deepseek-chat" }
        set { d.set(newValue.trimmingCharacters(in: .whitespacesAndNewlines), forKey: "apiModel") }
    }
}

// MARK: - Settings window

@MainActor
final class SettingsWindowController: NSObject, NSWindowDelegate {
    private var window: NSWindow?
    private let s = Settings.shared

    private var keyField: NSSecureTextField!
    private var baseField: NSTextField!
    private var modelField: NSTextField!
    private var loginBox: NSButton!
    private var layerPopup: NSPopUpButton!

    func show() {
        if window == nil { build() }
        loginBox.state = s.launchAtLogin ? .on : .off
        layerPopup.selectItem(at: s.alwaysOnTop ? 0 : 1)
        NSApp.activate(ignoringOtherApps: true)
        window?.makeKeyAndOrderFront(nil)
    }

    private func build() {
        let w = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 460, height: 560),
                         styleMask: [.titled, .closable], backing: .buffered, defer: false)
        w.title = "Olly Settings 🦧"
        w.isReleasedWhenClosed = false
        w.delegate = self

        let stack = NSStackView()
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.spacing = 12
        stack.edgeInsets = NSEdgeInsets(top: 20, left: 20, bottom: 20, right: 20)

        stack.addArrangedSubview(header("Olly"))
        stack.addArrangedSubview(row("Size", slider(s.size, 1.5, 4, #selector(sizeChanged(_:)), "Tiny", "Big")))
        stack.addArrangedSubview(row("Swinginess", slider(s.swing, 0, 1, #selector(swingChanged(_:)), "Calm", "Wild")))
        stack.addArrangedSubview(row("Activity", slider(s.activity, 0.3, 2, #selector(activityChanged(_:)), "Lazy", "Hyper")))

        let chat = NSPopUpButton(frame: .zero, pullsDown: false)
        chat.addItems(withTitles: ["Quiet", "Sometimes", "Chatty"])
        chat.selectItem(at: s.chattiness)
        chat.target = self
        chat.action = #selector(chattinessChanged(_:))
        stack.addArrangedSubview(row("Talks to himself", chat))

        let poop = NSPopUpButton(frame: .zero, pullsDown: false)
        poop.addItems(withTitles: ["Never", "Rarely", "Sometimes", "Often"])
        poop.selectItem(at: s.poopFrequency)
        poop.target = self
        poop.action = #selector(poopChanged(_:))
        stack.addArrangedSubview(row("Throws poop 💩", poop))

        layerPopup = NSPopUpButton(frame: .zero, pullsDown: false)
        layerPopup.addItems(withTitles: ["Above all windows", "Behind windows (on the desktop)"])
        layerPopup.target = self
        layerPopup.action = #selector(layerChanged(_:))
        stack.addArrangedSubview(row("Olly appears", layerPopup))

        stack.addArrangedSubview(checkbox("Grab things automatically while carried", s.autoGrab, #selector(autoGrabChanged(_:))))
        stack.addArrangedSubview(checkbox("Click a spot to drop him off while carrying", s.clickToDrop, #selector(clickDropChanged(_:))))
        loginBox = checkbox("Open Olly when I log in", s.launchAtLogin, #selector(loginChanged(_:)))
        stack.addArrangedSubview(loginBox)

        stack.addArrangedSubview(header("Chat"))
        keyField = NSSecureTextField()
        keyField.stringValue = s.apiKey
        keyField.placeholderString = "sk-…  (same key as Quacky works)"
        stack.addArrangedSubview(row("API key", field(keyField)))
        baseField = NSTextField()
        baseField.stringValue = s.apiBase
        stack.addArrangedSubview(row("API address", field(baseField)))
        modelField = NSTextField()
        modelField.stringValue = s.apiModel
        stack.addArrangedSubview(row("Model", field(modelField)))

        let note = NSTextField(labelWithString: "Works with DeepSeek or any OpenAI-compatible API (OpenRouter, Ollama…).")
        note.font = .systemFont(ofSize: 11)
        note.textColor = .secondaryLabelColor
        stack.addArrangedSubview(note)

        w.contentView = stack
        w.center()
        window = w
    }

    // MARK: Builders

    private func header(_ t: String) -> NSTextField {
        let l = NSTextField(labelWithString: t)
        l.font = .boldSystemFont(ofSize: 14)
        return l
    }

    private func row(_ label: String, _ control: NSView) -> NSStackView {
        let l = NSTextField(labelWithString: label)
        l.alignment = .right
        l.widthAnchor.constraint(equalToConstant: 110).isActive = true
        let r = NSStackView(views: [l, control])
        r.orientation = .horizontal
        r.spacing = 10
        return r
    }

    private func slider(_ value: Double, _ lo: Double, _ hi: Double, _ action: Selector,
                        _ loLabel: String, _ hiLabel: String) -> NSView {
        let sl = NSSlider(value: value, minValue: lo, maxValue: hi, target: self, action: action)
        sl.isContinuous = true
        sl.widthAnchor.constraint(equalToConstant: 180).isActive = true
        let a = NSTextField(labelWithString: loLabel)
        let b = NSTextField(labelWithString: hiLabel)
        for t in [a, b] { t.font = .systemFont(ofSize: 11); t.textColor = .secondaryLabelColor }
        let r = NSStackView(views: [a, sl, b])
        r.orientation = .horizontal
        r.spacing = 6
        return r
    }

    private func checkbox(_ title: String, _ on: Bool, _ action: Selector) -> NSButton {
        let c = NSButton(checkboxWithTitle: title, target: self, action: action)
        c.state = on ? .on : .off
        return c
    }

    private func field(_ f: NSTextField) -> NSTextField {
        f.widthAnchor.constraint(equalToConstant: 260).isActive = true
        f.target = self
        f.action = #selector(chatFieldsChanged)
        (f.cell as? NSTextFieldCell)?.sendsActionOnEndEditing = true
        return f
    }

    // MARK: Actions

    @objc private func sizeChanged(_ sender: NSSlider) { s.size = sender.doubleValue }
    @objc private func swingChanged(_ sender: NSSlider) { s.swing = sender.doubleValue }
    @objc private func activityChanged(_ sender: NSSlider) { s.activity = sender.doubleValue }
    @objc private func chattinessChanged(_ sender: NSPopUpButton) { s.chattiness = sender.indexOfSelectedItem }
    @objc private func poopChanged(_ sender: NSPopUpButton) { s.poopFrequency = sender.indexOfSelectedItem }
    @objc private func layerChanged(_ sender: NSPopUpButton) { s.alwaysOnTop = sender.indexOfSelectedItem == 0 }
    @objc private func autoGrabChanged(_ sender: NSButton) { s.autoGrab = sender.state == .on }
    @objc private func clickDropChanged(_ sender: NSButton) { s.clickToDrop = sender.state == .on }
    @objc private func loginChanged(_ sender: NSButton) {
        s.launchAtLogin = sender.state == .on
        sender.state = s.launchAtLogin ? .on : .off     // reflect what actually happened
    }
    @objc private func chatFieldsChanged() { saveChatFields() }

    private func saveChatFields() {
        guard keyField != nil else { return }
        s.apiKey = keyField.stringValue
        s.apiBase = baseField.stringValue
        s.apiModel = modelField.stringValue
    }

    func windowWillClose(_ notification: Notification) { saveChatFields() }
}
