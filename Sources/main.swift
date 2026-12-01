import AppKit
import QuartzCore

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    private let world: World
    private let olly: Olly
    private let chat: ChatController
    private var window: OverlayWindow!
    private var view: OverlayView!
    private var statusItem: NSStatusItem!
    private var debugItem: NSMenuItem!
    private var tickTimer: Timer?
    private var iconTimer: Timer?
    private var lastTick = CACurrentMediaTime()
    private var tickRemainder: Double = 0
    private var iconWarningShown = false
    private var iconFetchInFlight = false

    override init() {
        world = World()
        olly = Olly()
        chat = ChatController()
        super.init()
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.setActivationPolicy(.accessory)      // menu bar only, no Dock icon

        let frame = world.screenFrame
        window = OverlayWindow(contentRect: frame, styleMask: .borderless, backing: .buffered, defer: false)
        window.isOpaque = false
        window.backgroundColor = .clear
        window.hasShadow = false
        window.level = .statusBar                  // above normal windows and the Dock
        window.collectionBehavior = [.canJoinAllSpaces, .stationary, .ignoresCycle, .fullScreenAuxiliary]
        window.ignoresMouseEvents = true
        window.isReleasedWhenClosed = false
        window.setFrame(frame, display: false)

        view = OverlayView(frame: NSRect(origin: .zero, size: frame.size))
        view.screenOrigin = frame.origin
        window.contentView = view
        window.orderFrontRegardless()

        view.onRopeDrawn = { [weak self] a, b in self?.finishSetup(a, b) }
        olly.onSay = { [weak self] text in self?.showBubble(text) }
        chat.onReply = { [weak self] text in self?.olly.speak(text) }

        setupMenu()

        if world.hasRope {
            view.drawRope(world.ropePoints)
            olly.spawn(world: world, now: CACurrentMediaTime(), greeting: "I'm back! 🧡")
        } else {
            beginSetup()
        }

        let t = Timer(timeInterval: 1.0 / 60.0, target: self, selector: #selector(tick), userInfo: nil, repeats: true)
        RunLoop.main.add(t, forMode: .common)
        tickTimer = t

        let it = Timer(timeInterval: 4, target: self, selector: #selector(refreshIcons), userInfo: nil, repeats: true)
        RunLoop.main.add(it, forMode: .common)
        iconTimer = it
        refreshIcons()

        NotificationCenter.default.addObserver(self, selector: #selector(screensChanged),
                                               name: NSApplication.didChangeScreenParametersNotification, object: nil)
    }

    // MARK: Frame loop

    @objc private func tick() {
        let now = CACurrentMediaTime()
        let elapsed = now - lastTick
        lastTick = now
        guard !view.setupMode, olly.spawned else { return }

        // Fixed 60 Hz physics steps for stable swinging.
        tickRemainder = min(tickRemainder + elapsed, 3.0 / 60.0)
        let cursor = NSEvent.mouseLocation
        var steps = 0
        while tickRemainder >= 1.0 / 60.0 - 0.002 && steps < 3 {
            olly.step(dt: 1.0 / 60.0, cursor: cursor, world: world, now: now)
            tickRemainder -= 1.0 / 60.0
            steps += 1
        }
        if steps > 0 {
            view.updateOlly(image: olly.spriteImage(), pos: olly.pos, now: now)
        }
    }

    private func showBubble(_ text: String) {
        let duration = min(max(Double(text.count) * 0.07 + 2.0, 2.5), 12)
        view.showBubble(text, duration: duration, ollyPos: olly.pos)
    }

    // MARK: Rope setup

    private func beginSetup() {
        view.setSetupMode(true, hint: "Drag a line across the top of your screen to hang Olly's rope 🦧")
        window.ignoresMouseEvents = false
        NSApp.activate(ignoringOtherApps: true)
        window.makeKeyAndOrderFront(nil)
    }

    private func finishSetup(_ a: CGPoint, _ b: CGPoint) {
        world.setRope(a, b)
        view.setSetupMode(false)
        window.ignoresMouseEvents = true
        view.drawRope(world.ropePoints)
        view.updateDebug(world.debugPath())
        olly.spawn(world: world, now: CACurrentMediaTime())
    }

    // MARK: Desktop icons

    @objc private func refreshIcons() {
        guard !iconFetchInFlight else { return }
        iconFetchInFlight = true
        let h = NSScreen.screens.first?.frame.height ?? 0
        DispatchQueue.global(qos: .utility).async {
            let icons = DesktopIcons.fetch(mainScreenHeight: h)
            DispatchQueue.main.async { [weak self] in
                self?.applyIcons(icons)
            }
        }
    }

    private func applyIcons(_ icons: [DesktopIcon]?) {
        iconFetchInFlight = false
        if let icons = icons {
            world.setIcons(icons)
        } else if !iconWarningShown {
            iconWarningShown = true
            olly.speak("I can't see your desktop files 🙈 Let Olly control Finder in System Settings → Privacy & Security → Automation.")
        }
        view.updateDebug(world.debugPath())
    }

    @objc private func screensChanged() {
        world.updateScreen()
        let frame = world.screenFrame
        window.setFrame(frame, display: true)
        view.frame = NSRect(origin: .zero, size: frame.size)
        view.screenOrigin = frame.origin
        view.drawRope(world.ropePoints)
        view.updateDebug(world.debugPath())
    }

    // MARK: Menu bar

    private func setupMenu() {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        statusItem.button?.title = "🦧"

        let menu = NSMenu()
        menu.addItem(item("Talk to Olly…", #selector(talk), "t"))
        menu.addItem(.separator())
        menu.addItem(item("Back to Rope", #selector(backToRope), "b"))
        menu.addItem(item("Re-hang Rope…", #selector(rehang), ""))
        debugItem = item("Show Grab Spots", #selector(toggleDebug), "")
        menu.addItem(debugItem)
        menu.addItem(.separator())
        menu.addItem(item("Set API Key…", #selector(setKey), ""))
        menu.addItem(.separator())
        menu.addItem(item("Quit Olly", #selector(quit), "q"))
        statusItem.menu = menu
    }

    private func item(_ title: String, _ action: Selector, _ key: String) -> NSMenuItem {
        let i = NSMenuItem(title: title, action: action, keyEquivalent: key)
        i.target = self
        return i
    }

    @objc private func talk() { chat.show() }

    @objc private func backToRope() {
        guard world.hasRope else { beginSetup(); return }
        olly.spawn(world: world, now: CACurrentMediaTime(), greeting: "Back up I go!")
    }

    @objc private func rehang() { beginSetup() }

    @objc private func toggleDebug() {
        view.showDebug.toggle()
        debugItem.state = view.showDebug ? .on : .off
        view.updateDebug(world.debugPath())
    }

    @objc private func setKey() { chat.promptForKey() }

    @objc private func quit() { NSApp.terminate(nil) }
}

MainActor.assumeIsolated {
    let app = NSApplication.shared
    let delegate = AppDelegate()
    app.delegate = delegate
    app.run()
}
