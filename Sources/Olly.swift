import AppKit

// MARK: - Limbs

enum Limb: Int, CaseIterable {
    case leftHand = 0, rightHand, leftFoot, rightFoot

    var isHand: Bool { self == .leftHand || self == .rightHand }
    var side: CGFloat { (self == .leftHand || self == .leftFoot) ? -1 : 1 }

    /// Shoulder / hip position in sprite pixels relative to the torso center.
    var jointPx: CGPoint {
        switch self {
        case .leftHand:  return CGPoint(x: -9, y: 4)
        case .rightHand: return CGPoint(x: 9, y: 4)
        case .leftFoot:  return CGPoint(x: -5, y: -9)
        case .rightFoot: return CGPoint(x: 5, y: -9)
        }
    }

    /// How far the limb can stretch, in sprite pixels. Orangutan arms are long!
    var reachPx: CGFloat { isHand ? 21 : 9 }

    var name: String {
        switch self {
        case .leftHand: return "left hand"
        case .rightHand: return "right hand"
        case .leftFoot: return "left foot"
        case .rightFoot: return "right foot"
        }
    }
}

enum AnchorTarget: Equatable {
    case cursor
    case solid(id: String, offset: CGPoint)
}

enum LimbState {
    case free
    case reaching(target: AnchorTarget, fromOffset: CGPoint, t: CGFloat, duration: CGFloat)
    case anchored(AnchorTarget)
}

enum PoseMode { case carried, hanging, grounded, falling }

// MARK: - Olly

@MainActor
final class Olly {
    /// Screen points per sprite pixel — the Size setting.
    static var S: CGFloat { CGFloat(Settings.shared.size) }
    static let gravity: CGFloat = 2200             // pt/s²
    static var standHeight: CGFloat { 17 * S }     // torso center above the floor when standing
    static let flickSpeed: CGFloat = 3500          // fling the cursor this fast and he lets go

    private var settings: Settings { Settings.shared }
    /// 0 = calm, 1 = wild (Swinginess setting)
    private var swing: CGFloat { CGFloat(settings.swing) }
    private var lastNoGrabQuip: TimeInterval = 0

    private(set) var spawned = false
    private(set) var pos = CGPoint.zero            // torso center, Cocoa screen coords
    private var prev = CGPoint.zero                // previous position (Verlet integration)
    private var limbs: [LimbState] = Array(repeating: .free, count: 4)
    private var tipOffsets: [CGPoint]              // current hand/foot positions relative to `pos`, in points
    private var limbBlockedUntil: [TimeInterval] = [0, 0, 0, 0]
    private(set) var mode: PoseMode = .falling

    // Cursor interaction
    private var cursorArmed = true
    private var cursorBlockedUntil: TimeInterval = 0
    private var pickupTime: TimeInterval = 0
    private var pickupPos = CGPoint.zero
    private var pickupLimbs: [LimbState] = Array(repeating: .free, count: 4)
    private var pickupMode: PoseMode = .falling
    private var solidGrabBlockedUntil: TimeInterval = 0
    private var cursorVel = CGPoint.zero
    private var lastCursor: CGPoint?

    // Idle behaviour
    private var idleTimer: CGFloat = 3
    private var regripTimer: CGFloat = 0.5
    private var walkTime: CGFloat = 0
    private var walkDir: CGFloat = 1
    private var walkPhase: CGFloat = 0
    private var climbSteps = 0
    private var climbDir: CGFloat = 1
    private var climbLeadNext = true
    private var climbCooldown: CGFloat = 0
    private var swayPhase: CGFloat = 0

    // Face
    private var blinkTimer: CGFloat = 3
    private var blinkLeft: CGFloat = 0
    private var talkLeft: CGFloat = 0
    private var lookDX = 0
    private var time: CGFloat = 0

    /// Called when Olly wants to say something (speech bubble).
    var onSay: ((String) -> Void)?

    /// Called at the moment he lets go of a throw: (hand position, aim point).
    var onThrow: ((CGPoint, CGPoint) -> Void)?

    // Poop throwing
    private var throwTimer: CGFloat = 20
    private var throwHand: Limb?
    private var throwT: CGFloat = 0
    private var throwDir: CGFloat = 1
    private var throwReleased = false
    private var forceThrow = false
    private static let windup: CGFloat = 0.38
    private static let followThrough: CGFloat = 0.25

    init() {
        tipOffsets = Limb.allCases.map { ($0.jointPx + CGPoint(x: 0, y: -10)) * Olly.S }
    }

    // MARK: Helpers

    private func jointWorld(_ l: Limb) -> CGPoint { pos + l.jointPx * Olly.S }

    private func target(of s: LimbState) -> AnchorTarget? {
        switch s {
        case .free: return nil
        case .reaching(let t, _, _, _): return t
        case .anchored(let t): return t
        }
    }

    private func isSolidAnchored(_ s: LimbState) -> Bool {
        if case .anchored(let t) = s, case .solid = t { return true }
        return false
    }

    private func isAnchored(_ l: Limb, onSolid id: String) -> Bool {
        if case .anchored(let t) = limbs[l.rawValue], case .solid(let sid, _) = t, sid == id { return true }
        return false
    }

    private func isFree(_ l: Limb) -> Bool {
        if case .free = limbs[l.rawValue] { return true }
        return false
    }

    private func anchorPoint(_ t: AnchorTarget, cursor: CGPoint, world: World) -> CGPoint? {
        switch t {
        case .cursor: return cursor
        case .solid(let id, let off): return world.resolve(solidID: id, offset: off)
        }
    }

    private func anchoredPoint(_ l: Limb, world: World) -> CGPoint? {
        if case .anchored(let t) = limbs[l.rawValue], case .solid(let id, let off) = t {
            return world.resolve(solidID: id, offset: off)
        }
        return nil
    }

    var isHeld: Bool { limbs.contains { target(of: $0) == .cursor } }

    private var solidAnchorCount: Int { limbs.filter { isSolidAnchored($0) }.count }

    private func canGrabSolids(_ now: TimeInterval) -> Bool {
        if isHeld {
            // Must be carried a little way first, or he'd just re-grab what he was picked off.
            return now - pickupTime > 0.45 && pos.distance(to: pickupPos) > 70
        }
        return now > solidGrabBlockedUntil
    }

    private func reach(_ l: Limb, to t: AnchorTarget, duration: CGFloat) {
        limbs[l.rawValue] = .reaching(target: t, fromOffset: tipOffsets[l.rawValue], t: 0, duration: duration)
    }

    private func say(_ text: String) {
        talkLeft = min(2.0, CGFloat(text.count) * 0.06 + 0.4)
        onSay?(text)
    }

    func speak(_ text: String) { say(text) }   // chat replies & warnings: always shown

    /// Little remarks, filtered by the "Talks to himself" setting.
    private func quip(_ options: [String], idle: Bool = false) {
        let chance: Double
        switch settings.chattiness {
        case 0: chance = 0
        case 1: chance = idle ? 0.35 : 0.5
        default: chance = 1
        }
        if Double.random(in: 0..<1) < chance, let t = options.randomElement() { say(t) }
    }

    // MARK: Spawning

    /// Drops Olly from above onto the middle of the rope.
    func spawn(world: World, now: TimeInterval, greeting: String? = "Hi! I'm Olly! 🧡") {
        guard let a = world.ropeA, let b = world.ropeB,
              let mid = world.ropePoint(atX: (a.x + b.x) / 2)?.point else { return }
        let top = world.screenFrame.maxY
        pos = CGPoint(x: mid.x, y: min(top + 60, mid.y + 220))
        prev = pos
        limbs = Array(repeating: .free, count: 4)
        limbBlockedUntil = [0, 0, 0, 0]
        solidGrabBlockedUntil = 0
        cursorArmed = false
        climbSteps = 0
        walkTime = 0
        mode = .falling
        spawned = true
        if let g = greeting { say(g) }
    }

    // MARK: Simulation step

    /// Is the screen point `p` on Olly's body?
    func contains(_ p: CGPoint) -> Bool {
        guard spawned else { return false }
        let S = Olly.S
        let d = p - (pos + CGPoint(x: 0, y: 3 * S))
        let rx = 17 * S, ry = 22 * S
        return (d.x / rx) * (d.x / rx) + (d.y / ry) * (d.y / ry) < 1
    }

    /// Cursor is close enough that a grab might happen soon.
    func isNear(_ p: CGPoint) -> Bool { spawned && p.distance(to: pos) < 35 * Olly.S }

    /// `allowCursorGrab` is false when the cursor is over the chat window, or
    /// when Olly is behind a window that covers him.
    func step(dt: CGFloat, cursor: CGPoint, world: World, now: TimeInterval, allowCursorGrab: Bool = true) {
        guard spawned else { return }
        let S = Olly.S
        time += dt

        if let lc = lastCursor { cursorVel = lerp(cursorVel, (cursor - lc) / dt, 0.35) }
        lastCursor = cursor

        // 1. Let go of things that disappeared (e.g. a file was deleted).
        for l in Limb.allCases {
            if let t = target(of: limbs[l.rawValue]), anchorPoint(t, cursor: cursor, world: world) == nil {
                limbs[l.rawValue] = .free
            }
        }

        // 2. Cursor comes close → he grabs it.
        let grabCenter = pos + CGPoint(x: 0, y: 3 * S)
        let dc = cursor - grabCenter
        if dc.length > 47 * S { cursorArmed = true }
        let rx = 17 * S, ry = 22 * S
        let inRegion = (dc.x / rx) * (dc.x / rx) + (dc.y / ry) * (dc.y / ry) < 1
        if !isHeld && cursorArmed && inRegion && now > cursorBlockedUntil && allowCursorGrab {
            grabCursor(cursor, now: now)
        }

        // 3. Fling the cursor hard and he lets go.
        // (Only once he's been holding on a moment, so a cursor arriving fast isn't a "fling".)
        if isHeld && now - pickupTime > 0.15 && cursorVel.length > Olly.flickSpeed {
            releaseCursor(now: now, thrown: true)
        }

        // 4. Movement
        let held = isHeld
        let anchored = solidAnchorCount
        if mode == .grounded && !held && anchored == 0 {
            groundedUpdate(dt: dt, world: world)
        } else {
            let vel = pos - prev
            // Swinginess setting: 0 → swings die out almost at once, 1 → long swings.
            let damp: CGFloat = held ? lerp(0.86, 0.985, swing)
                              : anchored > 0 ? lerp(0.88, 0.99, swing)
                              : 0.998
            prev = pos
            pos = pos + vel * damp + CGPoint(x: 0, y: -Olly.gravity * dt * dt)

            // Arms/legs can't stretch past their reach: pull the body toward each grip.
            for _ in 0..<4 {
                for l in Limb.allCases {
                    guard case .anchored(let t) = limbs[l.rawValue],
                          let ap = anchorPoint(t, cursor: cursor, world: world) else { continue }
                    let d = jointWorld(l) - ap
                    let len = d.length
                    let r = l.reachPx * S
                    if len > r { pos = pos - d * ((len - r) / len) }
                }
            }

            // Floor (top of the Dock, or bottom of the screen)
            let groundY = world.floorY + Olly.standHeight
            if pos.y < groundY {
                pos.y = groundY
                prev.y = pos.y
                prev.x = lerp(prev.x, pos.x, 0.5)
                if held {
                    if canGrabSolids(now) {
                        releaseCursor(now: now, thrown: false)
                        land(now: now)
                        quip(["Home sweet Dock!", "Nice and solid.", "Thanks for the ride!"])
                    }
                } else if solidAnchorCount == 0 {
                    let wasFalling = mode == .falling
                    land(now: now)
                    if wasFalling { quip(["Oof! 🍌", "Made it!"]) }
                }
            }

            // Screen edges
            let f = world.screenFrame
            if pos.x < f.minX + 40 { pos.x = f.minX + 40; prev.x = pos.x }
            if pos.x > f.maxX - 40 { pos.x = f.maxX - 40; prev.x = pos.x }
            if pos.y > f.maxY - 20 { pos.y = f.maxY - 20; prev.y = min(prev.y, pos.y) }
        }

        // 5. Work out the pose mode
        if isHeld { mode = .carried }
        else if solidAnchorCount > 0 { mode = .hanging }
        else if mode != .grounded { mode = .falling }

        // 6. Limbs: dangle, reach, latch on.
        swayPhase += dt * 2.5
        let canGrab = canGrabSolids(now)
        for l in Limb.allCases {
            let i = l.rawValue
            switch limbs[i] {
            case .free:
                let joint = jointWorld(l)
                let restTip = joint + restOffsetPx(l) * S
                tipOffsets[i] = lerp(tipOffsets[i], restTip - pos, min(1, dt * 14))
                guard canGrab, mode != .grounded, now > limbBlockedUntil[i],
                      mode != .carried || settings.autoGrab else { break }
                // Feet only latch on while carried. Falling onto the rope he catches it with his
                // hands and hangs (feet grabbing too would leave him perched on the rope, which
                // breaks hand-over-hand climbing).
                guard l.isHand || mode == .carried else { break }
                let r = l.reachPx * S
                if let hit = world.nearestGrab(to: restTip, within: r * 0.85),
                   hit.point.distance(to: joint) <= r * 1.1 {
                    reach(l, to: .solid(id: hit.solidID, offset: hit.offset), duration: 0.12)
                }

            case .reaching(let t, let from, let progress, let duration):
                guard let ap = anchorPoint(t, cursor: cursor, world: world) else { limbs[i] = .free; break }
                let np = progress + dt / duration
                tipOffsets[i] = lerp(from, ap - pos, smoothstep(np))
                if np >= 1 {
                    limbs[i] = .anchored(t)
                    didAnchor(l, t, now: now, world: world)
                } else {
                    limbs[i] = .reaching(target: t, fromOffset: from, t: np, duration: duration)
                }

            case .anchored(let t):
                if let ap = anchorPoint(t, cursor: cursor, world: world) { tipOffsets[i] = ap - pos }
            }
        }

        // 7. Idle behaviour (and the occasional poop)
        updateThrow(dt: dt, cursor: cursor, now: now)
        idle(dt: dt, world: world, now: now)

        // 8. Face
        if dc.x < -25 { lookDX = -1 } else if dc.x > 25 { lookDX = 1 } else { lookDX = 0 }
        blinkTimer -= dt
        if blinkTimer <= 0 { blinkLeft = 0.13; blinkTimer = CGFloat.random(in: 2.5...5.5) }
        blinkLeft -= dt
        talkLeft -= dt
    }

    // MARK: Events

    private func grabCursor(_ cursor: CGPoint, now: TimeInterval) {
        let hand: Limb = cursor.x < pos.x ? .leftHand : .rightHand
        throwHand = nil
        pickupLimbs = limbs                              // remember where he was, for double-click
        pickupMode = mode
        limbs = Array(repeating: .free, count: 4)        // let go of everything else
        reach(hand, to: .cursor, duration: 0.08)
        pickupTime = now
        pickupPos = pos
        cursorArmed = false
        climbSteps = 0
        walkTime = 0
        mode = .carried
        quip(["Ook!", "Wheee!", "Up we go!", "Hehe!", "Where are we going?"])
    }

    private func releaseCursor(now: TimeInterval, thrown: Bool) {
        for l in Limb.allCases where target(of: limbs[l.rawValue]) == .cursor {
            limbs[l.rawValue] = .free
            limbBlockedUntil[l.rawValue] = now + (thrown ? 0.3 : 0.4)
        }
        cursorBlockedUntil = now + 0.6
        cursorArmed = false
        if thrown {
            solidGrabBlockedUntil = now + 0.25
            mode = .falling
            quip(["Whoaaa!", "Aaaah!", "Weeeee!"])
        }
    }

    private func land(now: TimeInterval) {
        mode = .grounded
        prev = pos
        for i in 0..<4 { limbs[i] = .free }
        idleTimer = CGFloat.random(in: 1.5...3) / CGFloat(settings.activity)
    }

    private func didAnchor(_ l: Limb, _ t: AnchorTarget, now: TimeInterval, world: World) {
        guard case .solid(let id, _) = t else { return }
        if isHeld {
            // Found something solid while being carried → let go of the cursor.
            releaseCursor(now: now, thrown: false)
            let kind = world.kind(of: id)
            let thing = kind == .icon ? "this file" : (kind == .spot ? "this spot" : "the rope")
            quip(["Got \(thing) with my \(l.name)!", "Grabbed it! (\(l.name))", "Mine now! 🧡"])
        }
        idleTimer = max(idleTimer, 1.5)
    }

    /// While carrying Olly, a click on the rope, a file or the Dock drops him off there.
    /// The click spot is where his hand is (he's holding the cursor), so this is
    /// "let go of the cursor and grab what's under it".
    func handleClick(at p: CGPoint, world: World, now: TimeInterval) {
        guard isHeld, settings.clickToDrop else { return }
        guard let hand = Limb.allCases.first(where: { target(of: limbs[$0.rawValue]) == .cursor }) else { return }
        let S = Olly.S

        if let hit = world.nearestGrab(to: p, within: 16 * S) {
            reach(hand, to: .solid(id: hit.solidID, offset: hit.offset), duration: 0.08)
            cursorBlockedUntil = now + 0.8
            cursorArmed = false
            solidGrabBlockedUntil = 0
            idleTimer = max(idleTimer, 2)
            quip(hit.kind == .icon ? ["I'll hang on this file!", "Comfy spot 🧡"] : ["Back on the rope!", "Thanks!"])
            return
        }
        if p.y < world.floorY + 25 * S {
            releaseCursor(now: now, thrown: false)
            mode = .falling
            quip(["Dropping off!", "Bye bye, cursor!"])
            return
        }
        if now - lastNoGrabQuip > 2 {
            lastNoGrabQuip = now
            say("Nothing to hold onto there 🙈")
        }
    }

    /// Double-click → chat. If he's being carried, he hops back to where you
    /// picked him up so he isn't stuck to the cursor while you type.
    func settleForChat(world: World, now: TimeInterval) {
        defer {
            cursorBlockedUntil = now + 1.5
            cursorArmed = false
        }
        guard isHeld else { return }

        if pickupMode == .hanging {
            var restored: [LimbState] = Array(repeating: .free, count: 4)
            var any = false
            for i in 0..<4 {
                if case .anchored(let t) = pickupLimbs[i], case .solid(let id, let off) = t,
                   world.resolve(solidID: id, offset: off) != nil {
                    restored[i] = pickupLimbs[i]
                    any = true
                }
            }
            if any {
                limbs = restored
                pos = pickupPos
                prev = pos
                mode = .hanging
                return
            }
        }
        if pickupMode == .grounded {
            limbs = Array(repeating: .free, count: 4)
            pos = CGPoint(x: pickupPos.x, y: world.floorY + Olly.standHeight)
            prev = pos
            walkTime = 0
            mode = .grounded
            return
        }
        releaseCursor(now: now, thrown: false)
        mode = .falling
    }

    // MARK: Poop throwing 💩

    /// Throw one right now (menu item), if he's in a position to.
    func throwNow() { forceThrow = true }

    /// Reaction after a poop lands.
    func reactToPoop(hit: Bool) {
        if hit {
            quip(["Bullseye! 💩", "Got you! Hehehe", "Ook ook! Direct hit!", "Splat! 😆"])
        } else if Double.random(in: 0..<1) < 0.4 {
            quip(["Missed! 😤", "You're quick!", "Next time…"], idle: true)
        }
    }

    private func resetThrowTimer() {
        // Average gap between throws for Rarely / Sometimes / Often
        let means: [CGFloat] = [0, 120, 45, 15]
        let m = means[min(max(settings.poopFrequency, 0), 3)]
        throwTimer = m * CGFloat.random(in: 0.5...1.5)
    }

    private func updateThrow(dt: CGFloat, cursor: CGPoint, now: TimeInterval) {
        let S = Olly.S
        guard let hand = throwHand else {
            // Waiting for the next throw
            if !forceThrow {
                guard settings.poopFrequency > 0 else { return }
                throwTimer -= dt
                guard throwTimer <= 0 else { return }
            }
            resetThrowTimer()
            forceThrow = false

            // Only when settled (hanging or standing), not mid-climb, and the cursor is in range.
            guard mode == .hanging || mode == .grounded, climbSteps == 0 else { return }
            let d = cursor - pos
            guard d.length > 30 * S, d.length < 1400 else { return }

            // Pick a hand on the target's side, without letting go of his last grip.
            throwDir = d.x >= 0 ? 1 : -1
            var h: Limb = throwDir > 0 ? .rightHand : .leftHand
            let other: Limb = h == .rightHand ? .leftHand : .rightHand
            if mode == .hanging && isSolidAnchored(limbs[h.rawValue]) && solidAnchorCount <= 1 {
                guard isFree(other) else { return }
                h = other
            }
            limbs[h.rawValue] = .free
            limbBlockedUntil[h.rawValue] = now + 1.6
            throwHand = h
            throwT = 0
            throwReleased = false
            quip(["Incoming! 💩", "Heads up!", "Hehehe…", "Catch!"], idle: true)
            return
        }

        throwT += dt
        if !throwReleased && throwT >= Olly.windup {
            throwReleased = true
            // Lead the target a little if the cursor is moving.
            let lead = cursorVel * 0.25
            let target = cursor + CGPoint(x: min(max(lead.x, -200), 200), y: min(max(lead.y, -200), 200))
            onThrow?(pos + tipOffsets[hand.rawValue], target)
            prev.x -= throwDir * 3 * swing          // recoil
        }
        if throwT >= Olly.windup + Olly.followThrough || isHeld {
            throwHand = nil
        }
    }

    // MARK: Poses

    /// Where a free limb's tip rests, relative to its joint, in sprite pixels.
    private func restOffsetPx(_ l: Limb) -> CGPoint {
        // Throwing arm: wind back over the shoulder, then fling toward the target.
        if let h = throwHand, h == l {
            if throwT < Olly.windup {
                let k = smoothstep(throwT / Olly.windup)
                return lerp(CGPoint(x: l.side * 2, y: -12), CGPoint(x: -throwDir * 9, y: 16), k)
            }
            return CGPoint(x: throwDir * 17, y: 5)
        }
        let s = l.side
        let sway = sin(swayPhase + (l.isHand ? 0 : 1.3) + (s > 0 ? 0.7 : 0))
        switch mode {
        case .falling:
            let flail = sin(time * 18 + (s > 0 ? 1.5 : 0))
            return l.isHand ? CGPoint(x: s * 8 + flail * 2, y: 14) : CGPoint(x: s * 4, y: -6 + flail)
        case .grounded:
            let walking = walkTime > 0
            let ph = walkPhase + (s > 0 ? .pi : 0)
            if l.isHand {
                return CGPoint(x: s * 3 + (walking ? -sin(ph) * 3 : 0), y: -17)
            }
            return walking ? CGPoint(x: s * 1 + sin(ph) * 2.5, y: -8 + max(0, cos(ph)) * 2)
                           : CGPoint(x: s * 1, y: -8)
        case .carried, .hanging:
            // Dangling limbs lag behind the swing.
            let lean = min(max(-(pos.x - prev.x) * 0.25, -4), 4)
            return l.isHand ? CGPoint(x: s * 2 + sway * 1.5 + lean, y: -17)
                            : CGPoint(x: s * 1 + sway * 0.8 + lean * 0.6, y: -8)
        }
    }

    // MARK: Idle

    private func groundedUpdate(dt: CGFloat, world: World) {
        pos.y = world.floorY + Olly.standHeight
        if walkTime > 0 {
            walkTime -= dt
            pos.x += walkDir * 18 * Olly.S * dt
            walkPhase += dt * 9
            let f = world.screenFrame
            if pos.x < f.minX + 60 { walkDir = 1 }
            if pos.x > f.maxX - 60 { walkDir = -1 }
        } else {
            walkPhase = 0
        }
        prev = pos
    }

    private func idle(dt: CGFloat, world: World, now: TimeInterval) {
        idleTimer -= dt
        regripTimer -= dt

        switch mode {
        case .hanging:
            // Free hands look for something to hold.
            if regripTimer <= 0 {
                regripTimer = CGFloat.random(in: 0.4...0.9)
                for hand in [Limb.leftHand, .rightHand] where isFree(hand) && now > limbBlockedUntil[hand.rawValue] {
                    let joint = jointWorld(hand)
                    let r = hand.reachPx * Olly.S
                    if let hit = world.nearestGrab(to: joint + CGPoint(x: hand.side * r * 0.3, y: r * 0.7), within: r),
                       hit.point.distance(to: joint) <= r * 1.1 {
                        reach(hand, to: .solid(id: hit.solidID, offset: hit.offset), duration: 0.25)
                        break
                    }
                }
            }
            climbUpdate(dt: dt, world: world)

            if idleTimer <= 0 && climbSteps == 0 {
                idleTimer = CGFloat.random(in: 3...7) / CGFloat(settings.activity)
                let bothOnRope = isAnchored(.leftHand, onSolid: "rope") && isAnchored(.rightHand, onSolid: "rope")
                let roll = Double.random(in: 0...1)
                if bothOnRope && roll < 0.45 {
                    // Feet let go so he can swing along hand over hand.
                    for foot in [Limb.leftFoot, .rightFoot] where !isFree(foot) {
                        limbs[foot.rawValue] = .free
                        limbBlockedUntil[foot.rawValue] = now + 3
                    }
                    climbSteps = Int.random(in: 2...5) * 2
                    climbLeadNext = true
                    if let a = world.ropeA, let b = world.ropeB {
                        // Head toward the middle if close to an end, otherwise random.
                        if pos.x - a.x < 120 { climbDir = 1 }
                        else if b.x - pos.x < 120 { climbDir = -1 }
                        else { climbDir = Bool.random() ? 1 : -1 }
                    }
                } else if roll < 0.65 && solidAnchorCount >= 2 {
                    // Let go with one hand and swing for a bit.
                    let hand: Limb = Bool.random() ? .leftHand : .rightHand
                    if isSolidAnchored(limbs[hand.rawValue]) {
                        limbs[hand.rawValue] = .free
                        limbBlockedUntil[hand.rawValue] = now + 2.5
                        prev.x -= hand.side * 4 * swing
                        quip(["One-handed! 💪", "Look at me!", "Wheee~"], idle: true)
                    }
                } else if roll < 0.85 {
                    prev.x += CGFloat.random(in: -6...6) * swing     // a little swing
                } else {
                    quip(["Ook ook!", "Nice view up here.", "Hang in there! 🧡", "Got any bananas?"], idle: true)
                }
            }

        case .grounded:
            if idleTimer <= 0 {
                idleTimer = CGFloat.random(in: 3...7) / CGFloat(settings.activity)
                let roll = Double.random(in: 0...1)
                if roll < 0.6 {
                    walkTime = CGFloat.random(in: 1.5...4)
                    walkDir = Bool.random() ? 1 : -1
                } else if roll < 0.75 {
                    quip(["*scratches head*", "Ook?", "Take me back up! (menu bar → Back to Rope)", "I miss my rope."], idle: true)
                }
            }

        case .carried, .falling:
            break
        }
    }

    /// Hand-over-hand movement along the rope.
    private func climbUpdate(dt: CGFloat, world: World) {
        guard climbSteps > 0 else { return }
        climbCooldown -= dt
        guard climbCooldown <= 0 else { return }
        let reachingAny = limbs.contains { if case .reaching = $0 { return true }; return false }
        guard !reachingAny else { return }

        let lead: Limb = climbDir > 0 ? .rightHand : .leftHand
        let trail: Limb = lead == .rightHand ? .leftHand : .rightHand
        guard let leadPt = anchoredPoint(lead, world: world),
              isAnchored(lead, onSolid: "rope"), isAnchored(trail, onSolid: "rope") else {
            climbSteps = 0; return
        }

        if climbLeadNext {
            guard let rp = world.ropePoint(atX: leadPt.x + climbDir * 34) else { climbSteps = 0; return }
            let target = rp.point
            if rp.atEnd && target.distance(to: leadPt) < 8 {
                climbDir *= -1          // end of the rope: turn around next time
                climbSteps = 0
                return
            }
            reach(lead, to: .solid(id: "rope", offset: target), duration: 0.22)
        } else {
            guard let rp = world.ropePoint(atX: leadPt.x - climbDir * 24) else { climbSteps = 0; return }
            reach(trail, to: .solid(id: "rope", offset: rp.point), duration: 0.22)
        }
        prev.x -= climbDir * 1.5 * swing   // body swings along
        climbLeadNext.toggle()
        climbSteps -= 1
        climbCooldown = 0.3
    }

    // MARK: Rendering

    func spriteImage() -> CGImage? {
        let S = Olly.S
        var tips: [CGPoint] = []
        for l in Limb.allCases {
            let rel = tipOffsets[l.rawValue] / S - l.jointPx            // joint → tip, in sprite px
            tips.append(l.jointPx + rel.clamped(to: l.reachPx * 1.1))
        }
        var face = SpriteFace()
        face.lookDX = lookDX
        face.blink = blinkLeft > 0
        if throwHand != nil {
            face.mouth = .smile
        } else if talkLeft > 0 {
            face.mouth = Int(time * 9) % 2 == 0 ? .oh : .smile
        } else {
            switch mode {
            case .falling: face.mouth = .oh
            case .carried: face.mouth = .smile
            default: face.mouth = .smile
            }
        }
        return OllySprite.render(tips: tips, face: face)
    }
}
