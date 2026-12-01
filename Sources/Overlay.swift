import AppKit
import QuartzCore

/// Borderless, transparent, full-screen window that floats above everything.
/// It ignores the mouse (clicks go straight through to your apps) except
/// during rope setup.
final class OverlayWindow: NSWindow {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { true }
}

@MainActor
final class OverlayView: NSView {
    /// Called with the two rope end points (screen coords) when the user finishes drawing.
    var onRopeDrawn: ((CGPoint, CGPoint) -> Void)?
    private(set) var setupMode = false

    private let ropeLayer = CAShapeLayer()
    private let ropeStrands = CAShapeLayer()
    private let pegLayer = CAShapeLayer()
    private let debugLayer = CAShapeLayer()
    private let ollyLayer = CALayer()
    private let bubbleLayer = CALayer()
    private let bubbleText = CATextLayer()
    private let dimLayer = CALayer()
    private let hintLayer = CATextLayer()

    private var dragStart: CGPoint?
    private var bubbleHideAt: CFTimeInterval = 0
    private let bubbleFont = NSFont.systemFont(ofSize: 13, weight: .semibold)
    private let bubbleMaxWidth: CGFloat = 250

    var showDebug = false { didSet { debugLayer.isHidden = !showDebug } }

    /// Screen origin of this view (to convert screen coords → view coords).
    var screenOrigin = CGPoint.zero

    override init(frame: NSRect) {
        super.init(frame: frame)
        wantsLayer = true
        guard let root = layer else { return }
        let scale = NSScreen.screens.first?.backingScaleFactor ?? 2

        dimLayer.backgroundColor = NSColor.black.withAlphaComponent(0.35).cgColor
        dimLayer.isHidden = true
        root.addSublayer(dimLayer)

        hintLayer.isHidden = true
        hintLayer.fontSize = 22
        hintLayer.font = NSFont.systemFont(ofSize: 22, weight: .bold)
        hintLayer.foregroundColor = NSColor.white.cgColor
        hintLayer.alignmentMode = .center
        hintLayer.isWrapped = true
        hintLayer.contentsScale = scale
        hintLayer.shadowOpacity = 0.6
        hintLayer.shadowRadius = 3
        hintLayer.shadowOffset = .zero
        root.addSublayer(hintLayer)

        for l in [ropeLayer, ropeStrands] {
            l.fillColor = nil
            l.lineWidth = 7
            l.lineCap = .round
            l.lineJoin = .round
        }
        ropeLayer.strokeColor = NSColor(red: 0.62, green: 0.42, blue: 0.22, alpha: 1).cgColor
        ropeStrands.strokeColor = NSColor(red: 0.40, green: 0.25, blue: 0.12, alpha: 1).cgColor
        ropeStrands.lineCap = .butt
        ropeStrands.lineWidth = 5
        ropeStrands.lineDashPattern = [3, 5]
        ropeLayer.shadowOpacity = 0.35
        ropeLayer.shadowRadius = 2
        ropeLayer.shadowOffset = CGSize(width: 0, height: -2)
        root.addSublayer(ropeLayer)
        root.addSublayer(ropeStrands)

        pegLayer.fillColor = NSColor(red: 0.30, green: 0.30, blue: 0.33, alpha: 1).cgColor
        pegLayer.strokeColor = NSColor(red: 0.15, green: 0.15, blue: 0.17, alpha: 1).cgColor
        pegLayer.lineWidth = 2
        root.addSublayer(pegLayer)

        debugLayer.fillColor = nil
        debugLayer.strokeColor = NSColor.systemGreen.withAlphaComponent(0.85).cgColor
        debugLayer.lineWidth = 3
        debugLayer.isHidden = true
        root.addSublayer(debugLayer)

        ollyLayer.magnificationFilter = .nearest
        ollyLayer.minificationFilter = .nearest
        ollyLayer.isHidden = true
        root.addSublayer(ollyLayer)

        bubbleLayer.backgroundColor = NSColor.white.cgColor
        bubbleLayer.borderColor = NSColor(red: 0.23, green: 0.10, blue: 0.04, alpha: 1).cgColor
        bubbleLayer.borderWidth = 2.5
        bubbleLayer.cornerRadius = 10
        bubbleLayer.shadowOpacity = 0.25
        bubbleLayer.shadowRadius = 4
        bubbleLayer.shadowOffset = CGSize(width: 0, height: -2)
        bubbleLayer.isHidden = true
        bubbleText.font = bubbleFont
        bubbleText.fontSize = bubbleFont.pointSize
        bubbleText.foregroundColor = NSColor(red: 0.23, green: 0.10, blue: 0.04, alpha: 1).cgColor
        bubbleText.alignmentMode = .center
        bubbleText.isWrapped = true
        bubbleText.contentsScale = scale
        bubbleLayer.addSublayer(bubbleText)
        root.addSublayer(bubbleLayer)
    }

    required init?(coder: NSCoder) { fatalError("not used") }

    private func toView(_ p: CGPoint) -> CGPoint { p - screenOrigin }
    private func toScreen(_ p: CGPoint) -> CGPoint { p + screenOrigin }

    private func noAnimation(_ body: () -> Void) {
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        body()
        CATransaction.commit()
    }

    override func layout() {
        super.layout()
        noAnimation {
            dimLayer.frame = bounds
            hintLayer.frame = CGRect(x: bounds.midX - 350, y: bounds.height * 0.55, width: 700, height: 90)
        }
    }

    // MARK: Rope

    func drawRope(_ points: [CGPoint]) {
        let path = CGMutablePath()
        let pegs = CGMutablePath()
        if let first = points.first, let last = points.last {
            path.move(to: toView(first))
            for p in points.dropFirst() { path.addLine(to: toView(p)) }
            for end in [first, last] {
                let v = toView(end)
                pegs.addEllipse(in: CGRect(x: v.x - 6, y: v.y - 6, width: 12, height: 12))
            }
        }
        noAnimation {
            ropeLayer.path = path
            ropeStrands.path = path
            pegLayer.path = pegs
        }
    }

    func updateDebug(_ path: CGPath) {
        var t = CGAffineTransform(translationX: -screenOrigin.x, y: -screenOrigin.y)
        let moved = path.copy(using: &t)
        noAnimation { debugLayer.path = moved }
    }

    // MARK: Olly + bubble

    func updateOlly(image: CGImage?, pos: CGPoint, now: CFTimeInterval) {
        let S = Olly.S
        let size = CGFloat(OllySprite.size) * S
        let v = toView(pos)
        noAnimation {
            ollyLayer.isHidden = false
            ollyLayer.contents = image
            ollyLayer.frame = CGRect(x: (v.x - CGFloat(OllySprite.originX) * S).rounded(),
                                     y: (v.y - CGFloat(OllySprite.originY) * S).rounded(),
                                     width: size, height: size)
            if !bubbleLayer.isHidden {
                if now > bubbleHideAt {
                    bubbleLayer.isHidden = true
                } else {
                    positionBubble(near: v)
                }
            }
        }
    }

    func showBubble(_ text: String, duration: CFTimeInterval, ollyPos: CGPoint) {
        let attr: [NSAttributedString.Key: Any] = [.font: bubbleFont]
        let r = (text as NSString).boundingRect(with: NSSize(width: bubbleMaxWidth, height: 1000),
                                                 options: [.usesLineFragmentOrigin, .usesFontLeading],
                                                 attributes: attr)
        let w = min(bubbleMaxWidth, ceil(r.width)) + 24
        let h = ceil(r.height) + 16
        noAnimation {
            bubbleText.string = text
            bubbleLayer.bounds = CGRect(x: 0, y: 0, width: w, height: h)
            bubbleText.frame = CGRect(x: 10, y: 6, width: w - 20, height: h - 12)
            bubbleLayer.isHidden = false
            positionBubble(near: toView(ollyPos))
        }
        bubbleHideAt = CACurrentMediaTime() + duration
    }

    private func positionBubble(near v: CGPoint) {
        let b = bubbleLayer.bounds
        let headTop = v.y + 22 * Olly.S
        var y = headTop + 8 + b.height / 2
        if y + b.height / 2 > bounds.maxY - 30 {
            // Too close to the top (e.g. hanging from the rope) → show it below him.
            y = v.y - 22 * Olly.S - b.height / 2
        }
        let x = min(max(v.x, b.width / 2 + 8), bounds.maxX - b.width / 2 - 8)
        bubbleLayer.position = CGPoint(x: x.rounded(), y: y.rounded())
    }

    // MARK: Rope setup

    func setSetupMode(_ on: Bool, hint: String = "") {
        setupMode = on
        noAnimation {
            dimLayer.frame = bounds
            hintLayer.frame = CGRect(x: bounds.midX - 350, y: bounds.height * 0.55, width: 700, height: 90)
            dimLayer.isHidden = !on
            hintLayer.isHidden = !on
            hintLayer.string = hint
            if on { ollyLayer.isHidden = true; bubbleLayer.isHidden = true }
        }
        window?.invalidateCursorRects(for: self)
    }

    override func resetCursorRects() {
        if setupMode { addCursorRect(bounds, cursor: .crosshair) }
    }

    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func mouseDown(with event: NSEvent) {
        guard setupMode else { return }
        dragStart = convert(event.locationInWindow, from: nil)
    }

    override func mouseDragged(with event: NSEvent) {
        guard setupMode, let s = dragStart else { return }
        let p = convert(event.locationInWindow, from: nil)
        drawRope(World.ropeCurve(toScreen(s), toScreen(p)))
    }

    override func mouseUp(with event: NSEvent) {
        guard setupMode, let s = dragStart else { return }
        dragStart = nil
        let p = convert(event.locationInWindow, from: nil)
        let midY = (s.y + p.y) / 2
        if s.distance(to: p) < 150 {
            drawRope([])
            noAnimation { hintLayer.string = "A bit longer! Drag a nice long rope for Olly 🦧" }
        } else if midY < bounds.height * 0.5 {
            drawRope([])
            noAnimation { hintLayer.string = "Higher up! Olly's rope goes near the TOP of the screen ☝️" }
        } else {
            onRopeDrawn?(toScreen(s), toScreen(p))
        }
    }
}
