import Foundation
import CoreGraphics

// Olly is drawn procedurally into a 64x64 pixel buffer every frame so his
// arms and legs can reach to wherever he's actually holding on
// (rope, cursor, a file...). The look is based on the reference sticker:
// chunky orange fur, peach face, big shiny eyes.

enum Mouth { case smile, flat, oh }

struct SpriteFace {
    var lookDX: Int = 0        // -1, 0, 1 : which way the eye shine sits
    var blink = false
    var mouth: Mouth = .smile
}

enum OllySprite {
    static let size = 64
    static let originX = 32     // torso center inside the canvas
    static let originY = 30     // (y measured upward)

    // 0xAARRGGBB
    static let outline: UInt32   = 0xFF3B1A0A
    static let furDark: UInt32   = 0xFF803010
    static let fur: UInt32       = 0xFFB04C1A
    static let furLight: UInt32  = 0xFFD66C2C
    static let belly: UInt32     = 0xFFDE8C50
    static let face: UInt32      = 0xFFF0BE8A
    static let muzzle: UInt32    = 0xFFE2A670
    static let muzzleShade: UInt32 = 0xFFC48254
    static let nostril: UInt32   = 0xFF784628
    static let lip: UInt32       = 0xFF8C5030
    static let eyeGlint: UInt32  = 0xFF5A4646
    static let brow: UInt32      = 0xFF96603E
    static let eye: UInt32       = 0xFF1E100A
    static let white: UInt32     = 0xFFFFFFFF
    static let palm: UInt32      = 0xFF60341E

    private struct Canvas {
        var px = [UInt32](repeating: 0, count: OllySprite.size * OllySprite.size)

        mutating func set(_ x: Int, _ y: Int, _ c: UInt32) {
            let cx = OllySprite.originX + x
            let cy = OllySprite.originY + y
            guard cx >= 0, cx < OllySprite.size, cy >= 0, cy < OllySprite.size else { return }
            px[(OllySprite.size - 1 - cy) * OllySprite.size + cx] = c
        }

        mutating func ellipse(_ ox: Int, _ oy: Int, _ rx: Int, _ ry: Int, _ color: UInt32, shade: Bool) {
            for y in -ry...ry {
                for x in -rx...rx {
                    let nx = Double(x) / (Double(rx) + 0.5)
                    let ny = Double(y) / (Double(ry) + 0.5)
                    guard nx * nx + ny * ny <= 1.0 else { continue }
                    var c = color
                    if shade {
                        if nx < -0.3 && ny > 0.2 { c = OllySprite.furLight }
                        else if nx > 0.5 || ny < -0.65 { c = OllySprite.furDark }
                        else if (x * 3 + y * 5) % 11 == 0 { c = OllySprite.furDark }
                    }
                    set(ox + x, oy + y, c)
                }
            }
        }

        mutating func stamp(_ x: Int, _ y: Int, _ r: Int, _ c: UInt32) {
            for dy in -r...r {
                for dx in -r...r where dx * dx + dy * dy <= r * r + 1 {
                    set(x + dx, y + dy, c)
                }
            }
        }

        /// Thick line; with `shaggy`, hair strands stick out both sides (orangutan arms).
        mutating func line(_ a: CGPoint, _ b: CGPoint, _ r: Int, _ c: UInt32, shaggy: Bool = false) {
            let n = Int(max(abs(b.x - a.x), abs(b.y - a.y))) + 1
            let len = max(a.distance(to: b), 0.001)
            let perp = CGPoint(x: -(b.y - a.y) / len, y: (b.x - a.x) / len)
            for i in 0...n {
                let t = CGFloat(i) / CGFloat(n)
                let x = Int((a.x + (b.x - a.x) * t).rounded())
                let y = Int((a.y + (b.y - a.y) * t).rounded())
                stamp(x, y, r, c)
                if shaggy && t > 0.15 && t < 0.85 && i % 2 == 0 {
                    let strand = CGFloat(i % 4 == 0 ? 3 : 2)
                    for sgn in [CGFloat(1), CGFloat(-1)] {
                        let far = perp * (sgn * (CGFloat(r) + strand - 1))
                        let near = perp * (sgn * CGFloat(r + 1))
                        set(x + Int(far.x.rounded()), y + Int(far.y.rounded()) - 1,
                            i % 4 == 0 ? c : OllySprite.furDark)
                        set(x + Int(near.x.rounded()), y + Int(near.y.rounded()), c)
                    }
                }
            }
        }

        mutating func outlinePass() {
            let s = OllySprite.size
            var add: [Int] = []
            for y in 0..<s {
                for x in 0..<s where px[y * s + x] == 0 {
                    let n = [(1, 0), (-1, 0), (0, 1), (0, -1)]
                    for (dx, dy) in n {
                        let xx = x + dx, yy = y + dy
                        guard xx >= 0, xx < s, yy >= 0, yy < s else { continue }
                        let v = px[yy * s + xx]
                        if v != 0 && v != OllySprite.outline { add.append(y * s + x); break }
                    }
                }
            }
            for i in add { px[i] = OllySprite.outline }
        }
    }

    /// `tips` are limb end points in sprite pixels relative to the torso center,
    /// ordered like `Limb.allCases` (leftHand, rightHand, leftFoot, rightFoot).
    static func render(tips: [CGPoint], face f: SpriteFace) -> CGImage? {
        var cv = Canvas()

        // Limbs first so the body overlaps their roots. Short legs, long shaggy arms.
        cv.line(Limb.leftFoot.jointPx, tips[Limb.leftFoot.rawValue], 2, fur)
        cv.line(Limb.rightFoot.jointPx, tips[Limb.rightFoot.rawValue], 2, fur)
        cv.line(Limb.leftHand.jointPx, tips[Limb.leftHand.rawValue], 2, fur, shaggy: true)
        cv.line(Limb.rightHand.jointPx, tips[Limb.rightHand.rawValue], 2, fur, shaggy: true)

        // Wide, hunched, pear-shaped body with shaggy edges
        cv.ellipse(0, -2, 10, 9, fur, shade: true)
        for (x, y) in [(-11, -4), (-11, -7), (11, -4), (11, -7), (-10, -10), (10, -10), (-3, -12), (3, -12), (0, -12)] {
            cv.set(x, y, furDark)
        }
        cv.ellipse(0, -3, 6, 6, belly, shade: false)

        // Head sits low into the shoulders, spiky red hair on top and sides
        cv.ellipse(0, 10, 9, 8, fur, shade: true)
        for (x, y) in [(-10, 12), (-11, 10), (-10, 8), (10, 12), (11, 10), (10, 8), (-12, 9), (12, 9),
                       (-4, 18), (-3, 19), (-1, 19), (0, 20), (1, 19), (3, 19), (4, 18), (-2, 18), (2, 18), (-5, 17), (5, 17)] {
            cv.set(x, y, fur)
        }
        for (x, y) in [(0, 21), (-3, 20), (3, 20)] { cv.set(x, y, furLight) }

        // Big round bare face
        cv.ellipse(0, 10, 7, 6, face, shade: false)

        // Heavy brow ridge
        for x in -6...6 where x != 0 { cv.set(x, 16, brow) }
        cv.set(-7, 15, brow); cv.set(7, 15, brow)

        // Big round shiny eyes (4x4 with rounded corners)
        for ex in [-6, 2] {
            if f.blink {
                for dx in 0...3 { cv.set(ex + dx, 12, eye) }
            } else {
                for dx in 0...3 {
                    for dy in 0...3 where !((dx == 0 || dx == 3) && (dy == 0 || dy == 3)) {
                        cv.set(ex + dx, 11 + dy, eye)
                    }
                }
                cv.set(ex + 1 + f.lookDX, 13, white)
                cv.set(ex + 2 + f.lookDX, 12, eyeGlint)
            }
        }

        // Big protruding orangutan muzzle
        cv.ellipse(0, 5, 6, 4, muzzle, shade: false)
        for x in -5...5 { cv.set(x, 1, muzzleShade) }
        cv.set(-6, 3, muzzleShade); cv.set(6, 3, muzzleShade)
        cv.set(-2, 8, nostril); cv.set(2, 8, nostril)

        // Mouth
        switch f.mouth {
        case .smile:
            for (x, y) in [(-4, 4), (-3, 3), (-2, 3), (-1, 3), (0, 3), (1, 3), (2, 3), (3, 3), (4, 4)] { cv.set(x, y, lip) }
        case .oh:
            for x in -1...1 { for y in 2...4 { cv.set(x, y, eye) } }
        case .flat:
            for x in -3...3 { cv.set(x, 3, lip) }
        }

        // Hands and feet drawn last so grips are always visible.
        for limb in Limb.allCases {
            let t = tips[limb.rawValue]
            let tx = Int(t.x.rounded()), ty = Int(t.y.rounded())
            for dx in -1...1 { for dy in -1...1 { cv.set(tx + dx, ty + dy, palm) } }
        }

        cv.outlinePass()
        return makeImage(cv.px)
    }

    private static func makeImage(_ px: [UInt32]) -> CGImage? {
        makeImage(px, width: size, height: size)
    }

    private static func makeImage(_ px: [UInt32], width: Int, height: Int) -> CGImage? {
        let data = px.withUnsafeBufferPointer { Data(buffer: $0) }
        guard let provider = CGDataProvider(data: data as CFData),
              let space = CGColorSpace(name: CGColorSpace.sRGB) else { return nil }
        let info = CGBitmapInfo(rawValue: CGImageAlphaInfo.premultipliedFirst.rawValue
                                | CGBitmapInfo.byteOrder32Little.rawValue)
        return CGImage(width: width, height: height, bitsPerComponent: 8, bitsPerPixel: 32,
                       bytesPerRow: width * 4, space: space, bitmapInfo: info,
                       provider: provider, decode: nil, shouldInterpolate: false,
                       intent: .defaultIntent)
    }

    /// Builds a small image from rows of characters; each character maps to a
    /// color in `palette`, anything else is transparent.
    static func pixelArt(_ rows: [String], _ palette: [Character: UInt32]) -> CGImage? {
        let w = rows.map { $0.count }.max() ?? 0
        let h = rows.count
        guard w > 0 else { return nil }
        var px = [UInt32](repeating: 0, count: w * h)
        for (y, row) in rows.enumerated() {
            for (x, ch) in row.enumerated() {
                if let c = palette[ch] { px[y * w + x] = c }
            }
        }
        return makeImage(px, width: w, height: h)
    }
}
