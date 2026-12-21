import CoreGraphics
import CoreText
import Foundation
import ImageIO
import XCTest
@testable import JarvisCore

/// Runs the real model through a real llama-server. Skipped unless `BENSON_LOCAL_CLICK_IT=1`.
///
///     BENSON_LOCAL_CLICK_IT=1 BENSON_LLAMA_SERVER=build/Benson.app/Contents/Helpers/llama-server swift test --filter LocalClickIntegrationTests
///
/// The model comes from Benson's own folder when installed, else from the Hugging Face cache.
/// `BENSON_LOCAL_CLICK_SHOTS` may point to a JSON list of `[png path, command, expected x, expected y]`
/// (pixels of the PNG, captured at 2x) for a report on real screenshots.
final class LocalClickIntegrationTests: XCTestCase {

    private func modelFiles() -> (weights: URL, projector: URL)? {
        if let installed = LocalClickModelFiles.installedPaths() { return installed }
        guard let w = LocalClickModelFiles.huggingFaceCacheBlob(for: LocalClickModelInfo.weights),
              let p = LocalClickModelFiles.huggingFaceCacheBlob(for: LocalClickModelInfo.projector) else { return nil }
        return (w, p)
    }

    private func serverBinary() -> URL? {
        let env = ProcessInfo.processInfo.environment
        if let path = env["BENSON_LLAMA_SERVER"], FileManager.default.isExecutableFile(atPath: path) {
            return URL(fileURLWithPath: path)
        }
        let repo = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        let vendor = repo.appendingPathComponent("Vendor/llama.cpp/b13368/llama-server")
        return FileManager.default.isExecutableFile(atPath: vendor.path) ? vendor : nil
    }

    private static func footprintMB(_ pid: pid_t) -> Double? {
        var info = rusage_info_v4()
        let ok = withUnsafeMutablePointer(to: &info) { ptr -> Bool in
            ptr.withMemoryRebound(to: rusage_info_t?.self, capacity: 1) { proc_pid_rusage(pid, RUSAGE_INFO_V4, $0) == 0 }
        }
        return ok ? Double(info.ri_phys_footprint) / 1_048_576 : nil
    }

    private static func residentMB(_ pid: pid_t) -> Double? {
        var info = rusage_info_v4()
        let ok = withUnsafeMutablePointer(to: &info) { ptr -> Bool in
            ptr.withMemoryRebound(to: rusage_info_t?.self, capacity: 1) { proc_pid_rusage(pid, RUSAGE_INFO_V4, $0) == 0 }
        }
        return ok ? Double(info.ri_resident_size) / 1_048_576 : nil
    }

    /// A 800 x 500 point dialog drawn at 2x: "Don't Save", "Cancel" and a blue "Save" button.
    private static func dialogImage() -> (image: CGImage, frame: CGRect, save: CGRect, cancel: CGRect)? {
        let scale: CGFloat = 2
        let size = CGSize(width: 800, height: 500)
        let w = Int(size.width * scale), h = Int(size.height * scale)
        guard let ctx = CGContext(data: nil, width: w, height: h, bitsPerComponent: 8, bytesPerRow: 0,
                                  space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue) else { return nil }
        ctx.scaleBy(x: scale, y: scale)
        // Flip so rects are in top-left points.
        ctx.translateBy(x: 0, y: size.height)
        ctx.scaleBy(x: 1, y: -1)
        func fill(_ r: CGRect, _ c: CGColor, radius: CGFloat = 0) {
            ctx.setFillColor(c)
            ctx.addPath(CGPath(roundedRect: r, cornerWidth: radius, cornerHeight: radius, transform: nil))
            ctx.fillPath()
        }
        func text(_ s: String, at p: CGPoint, size: CGFloat, color: CGColor, bold: Bool = false) {
            let font = CTFontCreateWithName((bold ? "Helvetica-Bold" : "Helvetica") as CFString, size, nil)
            let attr = NSAttributedString(string: s, attributes: [
                NSAttributedString.Key(kCTFontAttributeName as String): font,
                NSAttributedString.Key(kCTForegroundColorAttributeName as String): color
            ])
            let line = CTLineCreateWithAttributedString(attr)
            ctx.saveGState()
            ctx.textMatrix = CGAffineTransform(scaleX: 1, y: -1)
            ctx.textPosition = p
            CTLineDraw(line, ctx)
            ctx.restoreGState()
        }
        fill(CGRect(origin: .zero, size: size), CGColor(red: 0.30, green: 0.45, blue: 0.70, alpha: 1))
        let dialog = CGRect(x: 150, y: 120, width: 500, height: 240)
        fill(dialog, CGColor(gray: 0.97, alpha: 1), radius: 14)
        text("Do you want to save the changes", at: CGPoint(x: 190, y: 180), size: 18, color: CGColor(gray: 0.1, alpha: 1), bold: true)
        text("made to the document \"Notes\"?", at: CGPoint(x: 190, y: 206), size: 18, color: CGColor(gray: 0.1, alpha: 1), bold: true)
        text("Your changes will be lost if you don't save them.", at: CGPoint(x: 190, y: 240), size: 13, color: CGColor(gray: 0.35, alpha: 1))
        let dontSave = CGRect(x: 180, y: 300, width: 110, height: 30)
        let cancel = CGRect(x: 400, y: 300, width: 100, height: 30)
        let save = CGRect(x: 520, y: 300, width: 100, height: 30)
        fill(dontSave, CGColor(gray: 0.88, alpha: 1), radius: 7)
        fill(cancel, CGColor(gray: 0.88, alpha: 1), radius: 7)
        fill(save, CGColor(red: 0.0, green: 0.45, blue: 0.95, alpha: 1), radius: 7)
        text("Don't Save", at: CGPoint(x: 200, y: 320), size: 14, color: CGColor(gray: 0.1, alpha: 1))
        text("Cancel", at: CGPoint(x: 428, y: 320), size: 14, color: CGColor(gray: 0.1, alpha: 1))
        text("Save", at: CGPoint(x: 554, y: 320), size: 14, color: CGColor(gray: 1, alpha: 1), bold: true)
        guard let image = ctx.makeImage() else { return nil }
        return (image, CGRect(origin: .zero, size: size), save, cancel)
    }

    func testRealModelListAndScreenshotModes() async throws {
        guard ProcessInfo.processInfo.environment["BENSON_LOCAL_CLICK_IT"] == "1" else {
            throw XCTSkip("Set BENSON_LOCAL_CLICK_IT=1 to run the real model.")
        }
        let binary = try XCTUnwrap(serverBinary(), "no llama-server: set BENSON_LLAMA_SERVER")
        let files = try XCTUnwrap(modelFiles(), "model files not found")
        let scratch = FileManager.default.temporaryDirectory.appendingPathComponent("benson-local-click-it-\(UUID().uuidString)")
        let logURL = scratch.appendingPathComponent("server.log")
        let server = LocalClickServer(runDirectory: scratch.appendingPathComponent("run"), logURL: logURL, note: { print("LOCALCLICK note: \($0)") })
        defer { print("LOCALCLICK server log: \(logURL.path)") }
        let started = Date()
        let maybeEndpoint = await server.startForTesting(binary: binary, weights: files.weights, projector: files.projector)
        let ep = try XCTUnwrap(maybeEndpoint, "server did not start; see \(logURL.path)")
        let maybePID = await server.runningPIDForTesting()
        let pid = try XCTUnwrap(maybePID)
        print("LOCALCLICK server ready in \(LocalClickLayer.elapsedMs(since: started)) ms, binary \(binary.path)")
        print(String(format: "LOCALCLICK memory after load: footprint %.0f MB, resident %.0f MB", Self.footprintMB(pid) ?? -1, Self.residentMB(pid) ?? -1))

        // List mode (the model card's example list).
        let elements = [
            AXNodeSnapshot(id: 11, role: "AXButton", title: "New", value: nil, x: 10, y: 10, w: 60, h: 24),
            AXNodeSnapshot(id: 12, role: "AXButton", title: "Open", value: nil, x: 80, y: 10, w: 60, h: 24),
            AXNodeSnapshot(id: 13, role: "AXTextField", title: "Search", value: nil, x: 10, y: 50, w: 200, h: 24),
            AXNodeSnapshot(id: 14, role: "AXDockItem", title: "Firefox", value: nil, x: 300, y: 900, w: 60, h: 60)
        ]
        let items = LocalClickList.build(from: elements)
        let cases: [(String, LocalClickPolicy.ListDecision?)] = [
            ("open Firefox", .accept(nodeID: 14)),
            ("click open", .accept(nodeID: 12)),
            ("click the settings gear", .look),
            ("save the file", nil)
        ]
        for (command, expected) in cases {
            let r = await LocalClickLayer.runList(command: command, items: items, endpoint: ep, allowedNodeIDs: nil, minConfidence: LocalClickPolicy.fastPathMinConfidence)
            print("LOCALCLICK list \"\(command)\" -> \(r.answer.debugDescription) conf \(String(format: "%.3f", r.confidence)) \(r.ms) ms -> \(r.decision)")
            if let expected {
                XCTAssertEqual(r.decision, expected, command)
            } else if case .accept = r.decision {
                XCTFail("\(command) must not be accepted as a click")
            }
        }

        // Screenshot mode on a drawn dialog.
        let dialog = try XCTUnwrap(Self.dialogImage())
        for (command, rect) in [("click the Save button", dialog.save), ("click Cancel", dialog.cancel)] {
            let r = await LocalClickLayer.runScreenshot(command: command, image: dialog.image, displayFrame: dialog.frame, endpoint: ep)
            let p = try XCTUnwrap(r.point, "\(command): \(r.note) \(r.answer)")
            print("LOCALCLICK screenshot \"\(command)\" -> \(r.answer) point (\(Int(p.x)),\(Int(p.y))) target \(rect) conf \(String(format: "%.2f", r.confidence)) \(r.ms) ms (\(r.note))")
            XCTAssertTrue(rect.insetBy(dx: -4, dy: -4).contains(p), "\(command) landed at \(p), outside \(rect)")
            XCTAssertGreaterThanOrEqual(r.closeUpConfidence, LocalClickPolicy.closeUpMinConfidence, command)
        }
        let absent = await LocalClickLayer.runScreenshot(command: "click the Delete Account button", image: dialog.image, displayFrame: dialog.frame, endpoint: ep)
        print("LOCALCLICK screenshot absent target -> \(absent.answer) conf \(String(format: "%.2f", absent.confidence)) (\(absent.note))")

        // Optional: real screenshots.
        if let shotsPath = ProcessInfo.processInfo.environment["BENSON_LOCAL_CLICK_SHOTS"],
           let data = FileManager.default.contents(atPath: shotsPath),
           let shots = try JSONSerialization.jsonObject(with: data) as? [[Any]] {
            var within = 0
            var times: [Int] = []
            for shot in shots {
                guard shot.count >= 4, let path = shot[0] as? String, let command = shot[1] as? String,
                      let ex = (shot[2] as? NSNumber)?.doubleValue, let ey = (shot[3] as? NSNumber)?.doubleValue,
                      let src = CGImageSourceCreateWithURL(URL(fileURLWithPath: path) as CFURL, nil),
                      let image = CGImageSourceCreateImageAtIndex(src, 0, nil) else { continue }
                let frame = CGRect(x: 0, y: 0, width: Double(image.width) / 2, height: Double(image.height) / 2)
                let r = await LocalClickLayer.runScreenshot(command: command, image: image, displayFrame: frame, endpoint: ep)
                times.append(r.ms)
                let d: Double = r.point.map { hypot($0.x - ex / 2, $0.y - ey / 2) } ?? -1
                if d >= 0 && d <= 15 { within += 1 }
                print("LOCALCLICK shot \"\(command)\" -> \(r.point.map { "(\(Int($0.x)),\(Int($0.y)))" } ?? "none") off by \(Int(d)) pt, conf \(String(format: "%.2f", r.confidence)) (\(r.note), \(r.answer)), \(r.ms) ms, first-look gate \(r.firstConfidence >= LocalClickPolicy.screenshotMinConfidence ? "pass" : "needs a name match")")
            }
            let sorted = times.sorted()
            print("LOCALCLICK shots: \(within)/\(shots.count) within 15 pt of the expected point, median \(sorted.isEmpty ? 0 : sorted[sorted.count / 2]) ms")
        }
        print(String(format: "LOCALCLICK memory after requests: footprint %.0f MB, resident %.0f MB", Self.footprintMB(pid) ?? -1, Self.residentMB(pid) ?? -1))
        await server.stop(reason: "test finished")
    }
}
