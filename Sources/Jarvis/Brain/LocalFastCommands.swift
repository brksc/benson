import Foundation

/// Keyboard and typing commands the local click model may handle before the cloud planner. Pure, so the
/// shortcuts and the exclusions are unit-tested.
public enum LocalFastCommands {
    /// Anything destructive, hard to undo or that sends something goes to the cloud planner.
    private static let excludedWords: Set<String> = [
        "quit", "exit", "delete", "remove", "erase", "trash", "empty", "send", "submit", "post", "publish",
        "logout", "shutdown", "restart", "reboot", "format", "purchase", "buy", "pay", "order", "discard",
        "uninstall", "kill", "force", "reply", "forward", "share", "print", "lock", "sleep", "unsubscribe",
        "archive", "move", "rename", "overwrite", "replace", "clear"
    ]
    private static let excludedPhrases = [
        "log out", "sign out", "shut down", "close window", "close the window", "close this window",
        "close all", "close the app", "close app", "turn off", "factory reset"
    ]

    private static func words(_ text: String) -> [String] {
        text.lowercased().split(whereSeparator: { !($0.isLetter || $0.isNumber) }).map(String.init)
    }

    /// True when the command asks for something the fast path must never do.
    public static func isExcluded(_ command: String) -> Bool {
        let low = " " + words(command).joined(separator: " ") + " "
        if excludedPhrases.contains(where: { low.contains(" \($0) ") }) { return true }
        // "forward" is a navigation word in a browser ("go forward"), a mail action otherwise.
        let ws = Set(words(command))
        let hits = ws.intersection(excludedWords)
        if hits == ["forward"] && (ws.contains("go") || ws.contains("page")) { return false }
        return !hits.isEmpty
    }

    private static let keyCues = [
        "save", "undo", "redo", "copy", "paste", "cut", "find bar", "select all", "new tab", "close tab", "close this tab",
        "close the tab", "go back", "back a page", "previous page", "go forward", "next page", "refresh", "reload",
        "zoom in", "zoom out"
    ]

    /// Words a keyboard command may contain besides its action. Anything else ("copy the link", "save it
    /// as PDF") means the shortcut alone would not do what was asked.
    private static let keyCommandWords: Set<String> = [
        "the", "this", "that", "it", "a", "an", "my", "please", "now", "again", "file", "document", "page", "tab",
        "change", "changes", "last", "selection", "selected", "text", "everything", "all", "go", "back", "forward",
        "previous", "next", "open", "new", "close", "current", "one", "step", "edit", "bar", "find", "show", "refresh",
        "reload", "zoom", "in", "out", "save", "undo", "redo", "copy", "paste", "cut", "select", "to", "here",
        "benson", "can", "you"
    ]

    /// A short command that is one keyboard shortcut ("save the file", "undo that last change", "go back a
    /// page"). The model's answer decides which; this keeps everything else, and anything destructive, out.
    public static func mightBeKeyboardCommand(_ command: String) -> Bool {
        let low = command.lowercased().trimmingCharacters(in: CharacterSet.whitespacesAndNewlines.union(CharacterSet(charactersIn: ".!")))
        guard !low.isEmpty, !low.contains("?"), !low.contains(","), !isExcluded(low) else { return false }
        let ws = words(low)
        guard ws.count >= 1, ws.count <= 8 else { return false }
        guard ws.allSatisfy({ keyCommandWords.contains($0) }) else { return false }
        let padded = " " + ws.joined(separator: " ") + " "
        return keyCues.contains { padded.contains(" \($0) ") }
    }

    /// The shortcut for a `key <name>` answer in the frontmost app, or nil when there is none that is safe
    /// to press there. Only named actions are accepted; raw keys and combinations ("key enter", "key
    /// ctrl+w", "key down 5") go to the cloud planner.
    public static func shortcut(forKeyAnswer answer: String, frontmostApp: String) -> [String]? {
        let low = answer.lowercased().trimmingCharacters(in: .whitespaces)
        guard low.hasPrefix("key ") else { return nil }
        let name = String(low.dropFirst(4))
        guard !name.contains("+"), !name.contains(where: { $0.isNumber }) else { return nil }
        let key = name.filter { $0.isLetter }
        let app = frontmostApp.lowercased()
        let isBrowser = ["brave browser", "google chrome", "safari", "arc", "firefox", "microsoft edge", "orion"].contains(app)
        let hasTabs = isBrowser || ["finder", "terminal"].contains(app)
        switch key {
        case "save": return ["cmd", "s"]
        case "undo": return ["cmd", "z"]
        case "redo": return ["cmd", "shift", "z"]
        case "copy": return ["cmd", "c"]
        case "paste": return ["cmd", "v"]
        case "cut": return ["cmd", "x"]
        case "find", "search": return ["cmd", "f"]
        case "selectall", "all": return ["cmd", "a"]
        case "newtab", "tab": return hasTabs ? ["cmd", "t"] : nil
        case "closetab": return isBrowser ? ["cmd", "w"] : nil
        case "back": return isBrowser || app == "finder" ? ["cmd", "["] : nil
        case "forward": return isBrowser || app == "finder" ? ["cmd", "]"] : nil
        case "refresh", "reload": return isBrowser ? ["cmd", "r"] : nil
        case "zoomin": return isBrowser ? ["cmd", "="] : nil
        case "zoomout": return isBrowser ? ["cmd", "-"] : nil
        default: return nil
        }
    }

    public struct TypeRequest: Sendable, Equatable {
        /// The words to type, exactly as said.
        public let text: String
        /// The field they go into ("search", "subject").
        public let field: String
    }

    /// "type <words> in the <field> field": the words exactly as said and the field's name. The last
    /// " in " or " into " splits them; the field name is short and has no further steps.
    public static func typeIntoField(_ command: String) -> TypeRequest? {
        let trimmed = command.trimmingCharacters(in: .whitespacesAndNewlines)
        guard trimmed.lowercased().hasPrefix("type ") else { return nil }
        let body = String(trimmed.dropFirst(5))
        let low = body.lowercased()
        // The last " in " or " into "; at the same place the longer form (" in the ") wins.
        // Split into typed steps: one long inference chain here blows the type checker's
        // budget ("unable to type-check this expression in reasonable time").
        let candidates: [(Range<String.Index>, String.Index)] = [" into the ", " in the ", " into ", " in "]
            .compactMap { needle -> (Range<String.Index>, String.Index)? in
                guard let range = low.range(of: needle, options: .backwards) else { return nil }
                return (range, range.upperBound)
            }
        let splitRange = candidates.max { a, b in
            a.0.lowerBound != b.0.lowerBound ? a.0.lowerBound < b.0.lowerBound : a.1 < b.1
        }
        guard let (range, after) = splitRange else { return nil }
        let textEnd = body.index(body.startIndex, offsetBy: low.distance(from: low.startIndex, to: range.lowerBound))
        let fieldStart = body.index(body.startIndex, offsetBy: low.distance(from: low.startIndex, to: after))
        var text = String(body[..<textEnd]).trimmingCharacters(in: .whitespaces)
        var field = String(body[fieldStart...]).trimmingCharacters(in: CharacterSet.whitespaces.union(CharacterSet(charactersIn: ".!")))
        for quote in [("\"", "\""), ("\u{201C}", "\u{201D}"), ("'", "'")] where text.hasPrefix(quote.0) && text.hasSuffix(quote.1) && text.count >= 2 {
            text = String(text.dropFirst().dropLast())
        }
        for suffix in [" text field", " field", " box", " bar", " input"] where field.lowercased().hasSuffix(suffix) && field.count > suffix.count {
            field = String(field.dropLast(suffix.count))
            break
        }
        if field.lowercased().hasPrefix("the ") { field = String(field.dropFirst(4)) }
        let fieldWords = words(field)
        guard !text.isEmpty, text.count <= 500, !fieldWords.isEmpty, fieldWords.count <= 4,
              !fieldWords.contains(where: { ["and", "then", "press", "send", "submit", "enter"].contains($0) }) else {
            return nil
        }
        return TypeRequest(text: text, field: field)
    }
}
