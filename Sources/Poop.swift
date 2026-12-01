import AppKit

// 💩 Olly's poop projectiles: thrown in a ballistic arc at the cursor,
// with gravity, a little air drag, spin, one bounce off the floor, and splats.

struct PoopBall {
    var pos: CGPoint
    var vel: CGPoint
    var angle: CGFloat = 0
    var spin: CGFloat
    var bounces = 0
}

struct Splat {
    var pos: CGPoint
    var age: CGFloat = 0
    var life: CGFloat
    var angle: CGFloat
}

@MainActor
final class PoopManager {
    static let gravity: CGFloat = 1600          // pt/s² (a bit lighter than Olly so throws look floaty-fun)
    static let drag: CGFloat = 0.4              // per second
    static let restitution: CGFloat = 0.35      // how bouncy the floor is

    private(set) var balls: [PoopBall] = []
    private(set) var splats: [Splat] = []

    /// Called when a poop hits the cursor (true) or lands somewhere else (false).
    var onLand: ((Bool) -> Void)?

    /// Throws from `start` so it arrives at `target`, aiming with physics:
    /// pick a flight time from the distance, then solve for the launch velocity
    /// that lands there under gravity. Olly's aim is good but not perfect.
    func launch(from start: CGPoint, to target: CGPoint) {
        let g = PoopManager.gravity
        let k = PoopManager.drag
        let d = target - start
        let t = min(max(d.length / 750, 0.35), 1.0)               // seconds in the air
        // Exact solution with gravity g and linear drag k:
        //   x(t) = vx·(1−e^(−kt))/k,  y(t) = (vy + g/k)·(1−e^(−kt))/k − g·t/k
        let f = (1 - exp(-k * t)) / k
        var v = CGPoint(x: d.x / f, y: (d.y + g * t / k) / f - g / k)
        v = v * CGFloat.random(in: 0.93...1.07)
        v.x += CGFloat.random(in: -35...35)
        balls.append(PoopBall(pos: start, vel: v, spin: CGFloat.random(in: -12...12)))
        if balls.count > 10 { balls.removeFirst() }
    }

    func step(dt: CGFloat, cursor: CGPoint, world: World) {
        let S = Olly.S
        let radius = 4 * S
        let f = world.screenFrame

        for i in balls.indices.reversed() {
            var b = balls[i]
            let oldPos = b.pos
            // Exact per-step integration of gravity + linear drag (matches the aim maths).
            let g = PoopManager.gravity, k = PoopManager.drag
            let decay = exp(-k * dt)
            let fk = (1 - decay) / k
            b.pos = b.pos + CGPoint(x: b.vel.x * fk, y: (b.vel.y + g / k) * fk - g * dt / k)
            b.vel = CGPoint(x: b.vel.x * decay, y: (b.vel.y + g / k) * decay - g / k)
            b.angle += b.spin * dt

            // Direct hit on the cursor (swept along this frame's path so fast poop can't skip past it)
            if nearestPointOnSegment(cursor, oldPos, b.pos).distance(to: cursor) < 6 * S {
                addSplat(at: cursor, life: 1.6)
                balls.remove(at: i)
                onLand?(true)
                continue
            }

            // Floor (top of the Dock / bottom of the screen): bounce once, then splat
            if b.pos.y - radius < world.floorY {
                b.pos.y = world.floorY + radius
                if b.bounces >= 1 || abs(b.vel.y) < 220 {
                    addSplat(at: CGPoint(x: b.pos.x, y: world.floorY + 2 * S), life: 4, flat: true)
                    balls.remove(at: i)
                    onLand?(false)
                    continue
                }
                b.vel.y = -b.vel.y * PoopManager.restitution
                b.vel.x *= 0.6
                b.spin *= -0.5
                b.bounces += 1
            }

            // Off the side of the screen
            if b.pos.x < f.minX - 60 || b.pos.x > f.maxX + 60 || b.pos.y > f.maxY + 800 {
                balls.remove(at: i)
                continue
            }
            balls[i] = b
        }

        for i in splats.indices.reversed() {
            splats[i].age += dt
            if splats[i].age >= splats[i].life { splats.remove(at: i) }
        }
    }

    private func addSplat(at p: CGPoint, life: CGFloat, flat: Bool = false) {
        splats.append(Splat(pos: p, life: life, angle: flat ? 0 : CGFloat.random(in: -0.5...0.5)))
        if splats.count > 12 { splats.removeFirst() }
    }

    func clear() {
        balls = []
        splats = []
    }
}

// MARK: - Pixel art

enum PoopSprite {
    private static let palette: [Character: UInt32] = [
        "o": 0xFF3A2410, "b": 0xFF7A4A22, "l": 0xFFA56A36, "d": 0xFF603818,
    ]

    static let ball: CGImage? = OllySprite.pixelArt([
        "....oo....",
        "...obbo...",
        "..oblbbo..",
        "..odddbo..",
        ".oblbbbbo.",
        ".obbddddo.",
        "oblbbbbbbo",
        "obbbbbbbdo",
        ".oddddddo.",
        "..oooooo..",
    ], palette)

    static let splat: CGImage? = OllySprite.pixelArt([
        "...o.....o...",
        "..obo...obo..",
        ".obbbo.obbbo.",
        "obblbbobbbbbo",
        "obbbbbbbblbbo",
        ".ooobbbbbooo.",
        "....ooooo....",
    ], palette)
}
