import AppKit
import QuartzCore

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    private let world: World
    private let olly: Olly
    private let chat: ChatController
    private let settingsWindow: SettingsWindowController
    private let poop: PoopManager
    private var clickMonitor: Any?
    private var hideItem: NSMenuItem!
    private var hidden = false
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
    private var pendingClick: (point: CGPoint, time: CFTimeInterval)?
    private var spotsItem: NSMenuItem!
    private var onTopItem: NSMenuItem!

    override init() {
        world = World()
        olly = Olly()
        chat = ChatController()
        settingsWindow = SettingsWindowController()
        poop = PoopManager()
        super.init()
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.setActivationPolicy(.accessory)      // menu bar only, no Dock icon

        let frame = world.screenFrame
        window = OverlayWindow(contentRect: frame, styleMask: .borderless, backing: .buffered, defer: false)
        window.isOpaque = false
        window.backgroundColor = .clear
        window.hasShadow = false
        window.collectionBehavior = [.canJoinAllSpaces, .stationary, .ignoresCycle, .fullScreenAuxiliary]
        window.ignoresMouseEvents = true
        window.isReleasedWhenClosed = false
        window.setFrame(frame, display: false)

        view = OverlayView(frame: NSRect(origin: .zero, size: frame.size))
        view.screenOrigin = frame.origin
        window.contentView = view
        applyWindowLevel()
        window.orderFrontRegardless()

        view.onRopeDrawn = { [weak self] a, b in self?.finishSetup(a, b) }
        olly.onSay = { [weak self] text in self?.showBubble(text) }
        chat.onReply = { [weak self] text in self?.olly.speak(text) }
        olly.onThrow = { [weak self] start, target in self?.poop.launch(from: start, to: target) }
        poop.onLand = { [weak self] hit in self?.olly.reactToPoop(hit: hit) }
        view.onSpotEdit = { [weak self] a, b in self?.editSpot(a, b) }
        view.onEditDone = { [weak self] in self?.endSpotEditing() }
        Settings.shared.onChange = { [weak self] in self?.settingsChanged() }
        view.drawSpots(world.spots)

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

        // Clicks anywhere (Olly's window ignores the mouse, so watch them globally).
        // Mouse monitoring doesn't need any extra permission.
        clickMonitor = NSEvent.addGlobalMonitorForEvents(matching: .leftMouseDown) { [weak self] event in
            let count = event.clickCount
            let point = NSEvent.mouseLocation
            DispatchQueue.main.async { self?.mouseDown(at: point, clickCount: count) }
        }

        NotificationCenter.default.addObserver(self, selector: #selector(screensChanged),
                                               name: NSApplication.didChangeScreenParametersNotification, object: nil)
    }

    // MARK: Frame loop

    @objc private func tick() {
        let now = CACurrentMediaTime()
        let elapsed = now - lastTick
        lastTick = now
        guard !view.setupMode, !hidden, olly.spawned else { return }

        // Fixed 60 Hz physics steps for stable swinging.
        tickRemainder = min(tickRemainder + elapsed, 3.0 / 60.0)
        let cursor = NSEvent.mouseLocation

        // A single click waits one double-click interval, in case it's a double-click.
        if let pc = pendingClick, now - pc.time > NSEvent.doubleClickInterval {
            pendingClick = nil
            olly.handleClick(at: pc.point, world: world, now: now)
        }

        // Don't grab the cursor while it's over the chat box, or through a window that covers him.
        var allowGrab = true
        if let f = chat.visibleFrame, f.insetBy(dx: -30, dy: -30).contains(cursor) { allowGrab = false }
        if allowGrab && !Settings.shared.alwaysOnTop && !olly.isHeld && olly.isNear(cursor) && isCovered(cursor) {
            allowGrab = false
        }

        var steps = 0
        while tickRemainder >= 1.0 / 60.0 - 0.002 && steps < 3 {
            olly.step(dt: 1.0 / 60.0, cursor: cursor, world: world, now: now, allowCursorGrab: allowGrab)
            poop.step(dt: 1.0 / 60.0, cursor: cursor, world: world)
            tickRemainder -= 1.0 / 60.0
            steps += 1
        }
        if steps > 0 {
            view.updateOlly(image: olly.spriteImage(), pos: olly.pos, now: now)
            view.updatePoop(balls: poop.balls, splats: poop.splats)
        }
    }

    private func mouseDown(at p: CGPoint, clickCount: Int) {
        guard !view.setupMode, !hidden, olly.spawned else { return }
        let now = CACurrentMediaTime()

        if clickCount >= 2 {
            pendingClick = nil
            let onOlly = olly.isHeld
                || (olly.contains(p) && (Settings.shared.alwaysOnTop || !isCovered(p)))
            if onOlly { openChatWithOlly(now: now) }
            return
        }
        // Single click only matters while he's carried (drop-off). Wait to see if a second click follows.
        if olly.isHeld { pendingClick = (p, now) }
    }

    private func openChatWithOlly(now: CFTimeInterval) {
        olly.settleForChat(world: world, now: now)
        chat.show(near: olly.pos)
    }

    private func isCovered(_ p: CGPoint) -> Bool {
        WindowCover.isCovered(p, mainScreenHeight: NSScreen.screens.first?.frame.height ?? 0)
    }

    // MARK: Above / behind windows

    private func applyWindowLevel() {
        guard !view.setupMode else { return }          // editing always happens on top
        window.level = Settings.shared.alwaysOnTop
            ? .statusBar                                                        // above apps and the Dock
            : NSWindow.Level(rawValue: Int(CGWindowLevelForKey(.desktopIconWindow)) + 1)   // just above desktop icons
        if !hidden { window.orderFrontRegardless() }
        onTopItem?.state = Settings.shared.alwaysOnTop ? .on : .off
    }

    private func settingsChanged() {
        applyWindowLevel()
    }

    private func showBubble(_ text: String) {
        let duration = min(max(Double(text.count) * 0.07 + 2.0, 2.5), 12)
        view.showBubble(text, duration: duration, ollyPos: olly.pos)
    }

    // MARK: Rope setup

    private func beginSetup() {
        if view.editMode == .spots { endSpotEditing() }
        if hidden { toggleHidden() }
        window.level = .statusBar
        view.setSetupMode(true, hint: "Drag a line across the top of your screen to hang Olly's rope 🦧")
        window.ignoresMouseEvents = false
        NSApp.activate(ignoringOtherApps: true)
        window.makeKeyAndOrderFront(nil)
    }

    private func finishSetup(_ a: CGPoint, _ b: CGPoint) {
        world.setRope(a, b)
        view.setSetupMode(false)
        window.ignoresMouseEvents = true
        applyWindowLevel()
        view.drawRope(world.ropePoints)
        view.updateDebug(world.debugPath())
        olly.spawn(world: world, now: CACurrentMediaTime())
    }

    // MARK: Hang spots

    @objc private func toggleSpotEditing() {
        if view.editMode == .spots { endSpotEditing() } else { beginSpotEditing() }
    }

    private func beginSpotEditing() {
        guard view.editMode == .off else { return }
        if hidden { toggleHidden() }
        window.level = .statusBar
        view.setEditMode(.spots, hint: "Click to add a hang spot  •  Drag to add a branch  •  Click a spot to remove it  •  Press Return when done")
        window.ignoresMouseEvents = false
        NSApp.activate(ignoringOtherApps: true)
        window.makeKeyAndOrderFront(nil)
        window.makeFirstResponder(view)
        spotsItem.title = "Done Adding Hang Spots"
    }

    private func endSpotEditing() {
        guard view.editMode == .spots else { return }
        view.setEditMode(.off)
        window.ignoresMouseEvents = true
        applyWindowLevel()
        spotsItem.title = "Add Hang Spots…"
        view.updateDebug(world.debugPath())
    }

    private func editSpot(_ a: CGPoint, _ b: CGPoint) {
        if a.distance(to: b) < 1 {
            if !world.removeSpot(near: a) { world.addSpot(a, a) }    // click: toggle a peg
        } else {
            world.addSpot(a, b)                                      // drag: branch
        }
        view.drawSpots(world.spots)
        view.updateDebug(world.debugPath())
    }

    @objc private func clearSpots() {
        world.clearSpots()
        view.drawSpots(world.spots)
        view.updateDebug(world.debugPath())
        olly.speak("All my hang spots are gone! 🙈")
    }

    @objc private func toggleOnTop() {
        Settings.shared.alwaysOnTop.toggle()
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
        view.drawSpots(world.spots)
        view.updateDebug(world.debugPath())
    }

    // MARK: Menu bar

    private func setupMenu() {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        statusItem.button?.title = "🦧"

        let menu = NSMenu()
        menu.addItem(item("Talk to Olly…", #selector(talk), "t"))
        menu.addItem(item("Settings…", #selector(openSettings), ","))
        menu.addItem(item("Throw Poop! 💩", #selector(throwPoop), "p"))
        hideItem = item("Hide Olly", #selector(toggleHidden), "h")
        menu.addItem(hideItem)
        menu.addItem(.separator())
        menu.addItem(item("Back to Rope", #selector(backToRope), "b"))
        menu.addItem(item("Re-hang Rope…", #selector(rehang), ""))
        spotsItem = item("Add Hang Spots…", #selector(toggleSpotEditing), "")
        menu.addItem(spotsItem)
        menu.addItem(item("Clear Hang Spots", #selector(clearSpots), ""))
        menu.addItem(.separator())
        onTopItem = item("Keep Olly on Top of Windows", #selector(toggleOnTop), "")
        onTopItem.state = Settings.shared.alwaysOnTop ? .on : .off
        menu.addItem(onTopItem)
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

    @objc private func talk() { chat.show(near: olly.spawned ? olly.pos : nil) }

    @objc private func openSettings() { settingsWindow.show() }

    @objc private func throwPoop() { olly.throwNow() }

    @objc private func toggleHidden() {
        hidden.toggle()
        hideItem.title = hidden ? "Show Olly" : "Hide Olly"
        if hidden { window.orderOut(nil) } else { window.orderFrontRegardless() }
    }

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

// Top-level code isn't treated as main-actor code in Swift 5 mode, so say so explicitly.
MainActor.assumeIsolated {
    let app = NSApplication.shared
    let delegate = AppDelegate()
    app.delegate = delegate
    app.run()
}
