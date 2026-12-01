import CoreGraphics

// Small vector helpers so the physics code stays readable.

extension CGPoint {
    static func + (a: CGPoint, b: CGPoint) -> CGPoint { CGPoint(x: a.x + b.x, y: a.y + b.y) }
    static func - (a: CGPoint, b: CGPoint) -> CGPoint { CGPoint(x: a.x - b.x, y: a.y - b.y) }
    static func * (a: CGPoint, s: CGFloat) -> CGPoint { CGPoint(x: a.x * s, y: a.y * s) }
    static func / (a: CGPoint, s: CGFloat) -> CGPoint { CGPoint(x: a.x / s, y: a.y / s) }

    var length: CGFloat { (x * x + y * y).squareRoot() }

    func distance(to p: CGPoint) -> CGFloat { (self - p).length }

    /// Returns this vector shortened to `maxLen` if it is longer.
    func clamped(to maxLen: CGFloat) -> CGPoint {
        let l = length
        return l > maxLen && l > 0 ? self * (maxLen / l) : self
    }
}

func lerp(_ a: CGFloat, _ b: CGFloat, _ t: CGFloat) -> CGFloat { a + (b - a) * t }

func lerp(_ a: CGPoint, _ b: CGPoint, _ t: CGFloat) -> CGPoint {
    CGPoint(x: lerp(a.x, b.x, t), y: lerp(a.y, b.y, t))
}

func smoothstep(_ t: CGFloat) -> CGFloat {
    let c = min(max(t, 0), 1)
    return c * c * (3 - 2 * c)
}

func nearestPointOnSegment(_ p: CGPoint, _ a: CGPoint, _ b: CGPoint) -> CGPoint {
    let ab = b - a
    let len2 = ab.x * ab.x + ab.y * ab.y
    if len2 < 0.0001 { return a }
    var t = ((p.x - a.x) * ab.x + (p.y - a.y) * ab.y) / len2
    t = min(max(t, 0), 1)
    return a + ab * t
}
