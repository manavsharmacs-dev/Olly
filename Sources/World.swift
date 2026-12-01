import AppKit

// Everything Olly can hold on to. All coordinates are Cocoa global screen
// coordinates (origin bottom-left of the main display, y up), the same space
// NSEvent.mouseLocation uses.

enum SolidKind { case rope, icon, spot }

struct Solid {
    let id: String
    let kind: SolidKind
    var origin: CGPoint                    // grips are stored relative to this, so they follow if it moves
    var segments: [(CGPoint, CGPoint)]     // absolute coordinates
}

struct GrabHit {
    let solidID: String
    let kind: SolidKind
    let point: CGPoint
    let offset: CGPoint                    // point - solid.origin
}

struct DesktopIcon: Sendable {
    let name: String
    let center: CGPoint                    // Cocoa coords
}

// Approximate hit box around a desktop icon's position (points).
// Tweak these if the green "grab spots" don't line up with your icons.
enum IconBox {
    static let halfWidth: CGFloat = 32
    static let top: CGFloat = 34
    static let bottom: CGFloat = 30
}

@MainActor
final class World {
    private(set) var screenFrame: CGRect = .zero
    private(set) var floorY: CGFloat = 0           // top of the Dock (or bottom of screen)
    private(set) var ropeA: CGPoint?
    private(set) var ropeB: CGPoint?
    private(set) var ropePoints: [CGPoint] = []
    private(set) var solids: [String: Solid] = [:]
    /// Custom hang spots: a peg when a == b, otherwise a branch from a to b.
    private(set) var spots: [(CGPoint, CGPoint)] = []

    var hasRope: Bool { ropeA != nil && ropeB != nil }

    init() {
        updateScreen()
        loadRope()
        loadSpots()
    }

    func updateScreen() {
        guard let screen = NSScreen.screens.first else { return }
        screenFrame = screen.frame
        // visibleFrame excludes the Dock when it sits at the bottom, so its
        // minY is the Dock's top edge — Olly can stand on it.
        floorY = screen.visibleFrame.minY
    }

    // MARK: Rope

    private func loadRope() {
        let d = UserDefaults.standard
        guard d.object(forKey: "ropeAX") != nil else { return }
        let a = CGPoint(x: d.double(forKey: "ropeAX"), y: d.double(forKey: "ropeAY"))
        let b = CGPoint(x: d.double(forKey: "ropeBX"), y: d.double(forKey: "ropeBY"))
        applyRope(a, b)
    }

    func setRope(_ a: CGPoint, _ b: CGPoint) {
        let d = UserDefaults.standard
        let (l, r) = a.x <= b.x ? (a, b) : (b, a)
        d.set(Double(l.x), forKey: "ropeAX"); d.set(Double(l.y), forKey: "ropeAY")
        d.set(Double(r.x), forKey: "ropeBX"); d.set(Double(r.y), forKey: "ropeBY")
        applyRope(l, r)
    }

    func clearRope() {
        for k in ["ropeAX", "ropeAY", "ropeBX", "ropeBY"] { UserDefaults.standard.removeObject(forKey: k) }
        ropeA = nil; ropeB = nil; ropePoints = []
        solids["rope"] = nil
    }

    private func applyRope(_ a: CGPoint, _ b: CGPoint) {
        let (l, r) = a.x <= b.x ? (a, b) : (b, a)
        ropeA = l; ropeB = r
        ropePoints = World.ropeCurve(l, r)
        var segs: [(CGPoint, CGPoint)] = []
        for i in 0..<(ropePoints.count - 1) { segs.append((ropePoints[i], ropePoints[i + 1])) }
        solids["rope"] = Solid(id: "rope", kind: .rope, origin: .zero, segments: segs)
    }

    /// A gently sagging rope between two points.
    static func ropeCurve(_ a: CGPoint, _ b: CGPoint) -> [CGPoint] {
        let n = 32
        let sag = min(45, a.distance(to: b) * 0.07)
        return (0...n).map { i in
            let t = CGFloat(i) / CGFloat(n)
            return lerp(a, b, t) - CGPoint(x: 0, y: sag * 4 * t * (1 - t))
        }
    }

    /// Point on the rope at horizontal position x (clamped to the rope's ends).
    /// `atEnd` is true if x was past either end.
    func ropePoint(atX x: CGFloat) -> (point: CGPoint, atEnd: Bool)? {
        guard let first = ropePoints.first, let last = ropePoints.last else { return nil }
        if x <= first.x { return (first, true) }
        if x >= last.x { return (last, true) }
        for i in 0..<(ropePoints.count - 1) {
            let p = ropePoints[i], q = ropePoints[i + 1]
            if x >= p.x && x <= q.x {
                let t = q.x - p.x > 0.001 ? (x - p.x) / (q.x - p.x) : 0
                return (lerp(p, q, t), false)
            }
        }
        return (last, true)
    }

    // MARK: Hang spots

    private func loadSpots() {
        let raw = UserDefaults.standard.array(forKey: "hangSpots") as? [[Double]] ?? []
        spots = raw.compactMap { v in
            v.count == 4 ? (CGPoint(x: v[0], y: v[1]), CGPoint(x: v[2], y: v[3])) : nil
        }
        rebuildSpotSolids()
    }

    private func saveSpots() {
        let raw: [[Double]] = spots.map { [Double($0.0.x), Double($0.0.y), Double($0.1.x), Double($0.1.y)] }
        UserDefaults.standard.set(raw, forKey: "hangSpots")
        rebuildSpotSolids()
    }

    private static func spotID(_ a: CGPoint, _ b: CGPoint) -> String {
        "spot:\(Int(a.x)),\(Int(a.y)),\(Int(b.x)),\(Int(b.y))"
    }

    private func rebuildSpotSolids() {
        for key in solids.keys where key.hasPrefix("spot:") { solids[key] = nil }
        for (a, b) in spots {
            let id = World.spotID(a, b)
            let seg: (CGPoint, CGPoint) = a.distance(to: b) < 1
                ? (CGPoint(x: a.x - 10, y: a.y), CGPoint(x: a.x + 10, y: a.y))   // peg: short bar
                : (a, b)                                                        // branch
            solids[id] = Solid(id: id, kind: .spot, origin: .zero, segments: [seg])
        }
    }

    func addSpot(_ a: CGPoint, _ b: CGPoint) {
        spots.append((a, b))
        saveSpots()
    }

    /// Removes the spot closest to `p` if one is within `radius`. Returns true if removed.
    @discardableResult
    func removeSpot(near p: CGPoint, within radius: CGFloat = 18) -> Bool {
        var bestIndex: Int?
        var bestD = radius
        for (i, (a, b)) in spots.enumerated() {
            let d = nearestPointOnSegment(p, a, b).distance(to: p)
            if d < bestD { bestD = d; bestIndex = i }
        }
        guard let i = bestIndex else { return false }
        spots.remove(at: i)
        saveSpots()
        return true
    }

    func clearSpots() {
        spots = []
        saveSpots()
    }

    // MARK: Desktop icons

    func setIcons(_ icons: [DesktopIcon]) {
        for key in solids.keys where key.hasPrefix("icon:") { solids[key] = nil }
        for icon in icons {
            let c = icon.center
            let w = IconBox.halfWidth, t = IconBox.top, b = IconBox.bottom
            let tl = CGPoint(x: c.x - w, y: c.y + t), tr = CGPoint(x: c.x + w, y: c.y + t)
            let bl = CGPoint(x: c.x - w, y: c.y - b), br = CGPoint(x: c.x + w, y: c.y - b)
            let id = "icon:" + icon.name
            solids[id] = Solid(id: id, kind: .icon, origin: c,
                               segments: [(tl, tr), (tl, bl), (tr, br), (bl, br)])
        }
    }

    // MARK: Queries

    func resolve(solidID: String, offset: CGPoint) -> CGPoint? {
        guard let s = solids[solidID] else { return nil }
        return s.origin + offset
    }

    func kind(of solidID: String) -> SolidKind? { solids[solidID]?.kind }

    /// Closest grabbable point to `p` within `radius`.
    func nearestGrab(to p: CGPoint, within radius: CGFloat) -> GrabHit? {
        var best: GrabHit?
        var bestD = radius
        for s in solids.values {
            for (a, b) in s.segments {
                let q = nearestPointOnSegment(p, a, b)
                let d = q.distance(to: p)
                if d < bestD {
                    bestD = d
                    best = GrabHit(solidID: s.id, kind: s.kind, point: q, offset: q - s.origin)
                }
            }
        }
        return best
    }

    /// Path of every grab spot, for the "Show Grab Spots" debug view.
    func debugPath() -> CGPath {
        let path = CGMutablePath()
        for s in solids.values {
            for (a, b) in s.segments {
                path.move(to: a); path.addLine(to: b)
            }
        }
        return path
    }
}

// MARK: - Finder desktop icon positions

enum DesktopIcons {
    /// Asks Finder (via AppleScript) where the desktop icons are.
    /// Returns nil if Finder automation was denied or failed.
    /// Runs synchronously — call it off the main thread.
    static func fetch(mainScreenHeight: CGFloat) -> [DesktopIcon]? {
        let script = """
        tell application "Finder"
            set out to ""
            repeat with i in (every item of desktop)
                try
                    set p to desktop position of i
                    set out to out & (name of i) & tab & (item 1 of p) & tab & (item 2 of p) & linefeed
                end try
            end repeat
            return out
        end tell
        """
        let proc = Process()
        proc.executableURL = URL(fileURLWithPath: "/usr/bin/osascript")
        proc.arguments = ["-e", script]
        let out = Pipe()
        proc.standardOutput = out
        proc.standardError = Pipe()
        do { try proc.run() } catch { return nil }
        let data = out.fileHandleForReading.readDataToEndOfFile()
        proc.waitUntilExit()
        guard proc.terminationStatus == 0, let text = String(data: data, encoding: .utf8) else { return nil }

        var icons: [DesktopIcon] = []
        for line in text.split(separator: "\n") {
            let parts = line.split(separator: "\t", omittingEmptySubsequences: false)
            guard parts.count >= 3,
                  let x = Double(parts[parts.count - 2].trimmingCharacters(in: .whitespaces)),
                  let y = Double(parts[parts.count - 1].trimmingCharacters(in: .whitespaces)) else { continue }
            let name = parts[0..<(parts.count - 2)].joined(separator: "\t")
            // Finder uses top-left origin; flip to Cocoa.
            icons.append(DesktopIcon(name: name, center: CGPoint(x: x, y: mainScreenHeight - y)))
        }
        return icons
    }
}

// MARK: - Is a window covering this point?

enum WindowCover {
    /// True if a normal app window (not Olly's own) covers the screen point `p`
    /// (Cocoa coords). Reading window bounds needs no special permission.
    static func isCovered(_ p: CGPoint, mainScreenHeight: CGFloat) -> Bool {
        guard let info = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements],
                                                    kCGNullWindowID) as? [[String: Any]] else { return false }
        let q = CGPoint(x: p.x, y: mainScreenHeight - p.y)      // window list uses top-left origin
        let me = ProcessInfo.processInfo.processIdentifier
        for w in info {
            guard let layer = w[kCGWindowLayer as String] as? Int, layer == 0 else { continue }
            if let pid = w[kCGWindowOwnerPID as String] as? Int32, pid == me { continue }
            if let alpha = w[kCGWindowAlpha as String] as? Double, alpha < 0.05 { continue }
            guard let bounds = w[kCGWindowBounds as String] as? [String: Any],
                  let rect = CGRect(dictionaryRepresentation: bounds as CFDictionary) else { continue }
            if rect.contains(q) { return true }
        }
        return false
    }
}
