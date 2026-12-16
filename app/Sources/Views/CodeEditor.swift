// Trình soạn thảo mã/cấu hình: chữ monospace, tô màu theo định dạng, gạch chân lỗi, số dòng (macOS), Tab = dấu cách,
// tự thụt lề khi xuống dòng, Shift+Tab, ⌘/ chú thích, KHÔNG tự đổi nháy/gạch ("smart quotes" làm hỏng JSON/YAML).
// macOS: NSTextView (TextKit 1) · iOS: UITextView + thanh phím phụ. Logic soạn thảo nằm ở Models/ConfigFile.swift.
import SwiftUI

struct JumpRequest: Equatable { let id = UUID(); let offset: Int; let length: Int }

struct CursorInfo: Equatable { var line = 1; var col = 1; var selected = 0 }

struct CodeEditorStyle: Equatable {
    var format: ConfigFormat
    var indentUnit: String
    var fontSize: CGFloat
    var wrap: Bool
    var maskSecrets: Bool
    var highlight: Bool
    var syntax: SyntaxTheme = SyntaxTheme.all[0]
    var dark = false
}

#if os(macOS)
import AppKit

private func tokenColor(_ k: TokenKind, _ st: CodeEditorStyle) -> NSColor {
    if let m = st.syntax.colors(dark: st.dark), let hex = m[k] {
        let c = ColorMath.rgb(hex)
        return NSColor(srgbRed: c.r, green: c.g, blue: c.b, alpha: 1)
    }
    return systemTokenColor(k)
}

private func systemTokenColor(_ k: TokenKind) -> NSColor {
    switch k {
    case .comment: return .secondaryLabelColor
    case .key: return .systemTeal
    case .string: return .systemGreen
    case .number: return .systemOrange
    case .keyword: return .systemPurple
    case .section: return .systemIndigo
    case .anchor: return .systemPink
    case .secret: return .textColor
    }
}

final class CodeTextView: NSTextView {
    var format: ConfigFormat = .plain
    var indentUnit = "  "

    private func apply(_ e: TextEdit) {
        insertText(e.replacement, replacementRange: e.range)
        setSelectedRange(e.selection)
    }
    override func insertTab(_ sender: Any?) {
        if hasMarkedText() { super.insertTab(sender); return }
        apply(ConfigEdit.indent(text: string, selection: selectedRange(), unit: indentUnit))
    }
    override func insertBacktab(_ sender: Any?) {
        apply(ConfigEdit.outdent(text: string, selection: selectedRange(), unit: indentUnit))
    }
    override func insertNewline(_ sender: Any?) {
        if hasMarkedText() { super.insertNewline(sender); return }
        let ind = ConfigEdit.newlineIndent(text: string, cursor: selectedRange().location, format: format, unit: indentUnit)
        insertText("\n" + ind, replacementRange: selectedRange())
    }
    override func performKeyEquivalent(with event: NSEvent) -> Bool {
        if event.modifierFlags.intersection(.deviceIndependentFlagsMask) == .command,
           event.charactersIgnoringModifiers == "/", window?.firstResponder === self, let p = format.commentPrefix {
            apply(ConfigEdit.toggleComment(text: string, selection: selectedRange(), prefix: p))
            return true
        }
        return super.performKeyEquivalent(with: event)
    }
}

/// Cột số dòng; dòng có lỗi/cảnh báo đổi màu + chấm.
final class LineNumberRuler: NSRulerView {
    weak var tv: NSTextView?
    var errorLines: Set<Int> = []
    var warnLines: Set<Int> = []
    var fontSize: CGFloat = 11
    private var starts: [Int] = [0]

    init(scrollView: NSScrollView, textView: NSTextView) {
        tv = textView
        super.init(scrollView: scrollView, orientation: .verticalRuler)
        clientView = textView
        ruleThickness = 40
        scrollView.contentView.postsBoundsChangedNotifications = true
        NotificationCenter.default.addObserver(self, selector: #selector(scrolled), name: NSView.boundsDidChangeNotification, object: scrollView.contentView)
    }
    required init(coder: NSCoder) { fatalError("init(coder:) not supported") }
    deinit { NotificationCenter.default.removeObserver(self) }

    @objc private func scrolled() { needsDisplay = true }

    /// Gọi sau mỗi lần văn bản/đánh dấu thay đổi.
    func refresh() {
        let u = Array((tv?.string ?? "").utf16)
        var s = [0]
        for (i, c) in u.enumerated() where c == 0x0A { s.append(i + 1) }
        starts = s
        let digits = String(s.count).count
        let w = CGFloat(Swift.max(3, digits)) * (fontSize * 0.62) + 18
        if abs(ruleThickness - w) > 0.5 { ruleThickness = w }
        needsDisplay = true
    }

    private func lineNumber(at offset: Int) -> Int {
        var lo = 0, hi = starts.count - 1
        while lo < hi { let mid = (lo + hi + 1) / 2; if starts[mid] <= offset { lo = mid } else { hi = mid - 1 } }
        return lo + 1
    }

    override func drawHashMarksAndLabels(in rect: NSRect) {
        guard let tv, let lm = tv.layoutManager, let tc = tv.textContainer, let sv = scrollView else { return }
        NSColor.windowBackgroundColor.setFill()
        bounds.fill()
        NSColor.separatorColor.setFill()
        NSRect(x: bounds.maxX - 1, y: bounds.minY, width: 1, height: bounds.height).fill()

        let font = NSFont.monospacedDigitSystemFont(ofSize: fontSize, weight: .regular)
        let visible = sv.contentView.bounds
        let glyphs = lm.glyphRange(forBoundingRect: visible, in: tc)
        let chars = lm.characterRange(forGlyphRange: glyphs, actualGlyphRange: nil)
        let ns = tv.string as NSString
        let relY = convert(NSPoint.zero, from: tv).y + tv.textContainerOrigin.y

        func draw(_ n: Int, y: CGFloat, h: CGFloat) {
            let color: NSColor = errorLines.contains(n) ? .systemRed : (warnLines.contains(n) ? .systemOrange : .tertiaryLabelColor)
            let str = NSAttributedString(string: "\(n)", attributes: [.font: font, .foregroundColor: color])
            let sz = str.size()
            str.draw(at: NSPoint(x: bounds.maxX - sz.width - 8, y: y + (h - sz.height) / 2))
            if errorLines.contains(n) || warnLines.contains(n) {
                color.setFill()
                NSBezierPath(ovalIn: NSRect(x: 4, y: y + h / 2 - 2.5, width: 5, height: 5)).fill()
            }
        }

        var idx = chars.location
        var n = lineNumber(at: idx)
        while true {
            if idx >= ns.length {
                let r = lm.extraLineFragmentRect
                if r.height > 0 { draw(n, y: relY + r.minY, h: r.height) }
                else if ns.length == 0 { draw(1, y: relY, h: fontSize + 4) }
                break
            }
            let lr = ns.lineRange(for: NSRange(location: idx, length: 0))
            let g = lm.glyphIndexForCharacter(at: lr.location)
            let fr = lm.lineFragmentRect(forGlyphAt: g, effectiveRange: nil)
            let y = relY + fr.minY
            draw(n, y: y, h: fr.height)
            if y > bounds.height { break }
            idx = NSMaxRange(lr)
            n += 1
        }
    }
}

struct CodeEditor: NSViewRepresentable {
    @Binding var text: String
    let loadID: UUID
    let style: CodeEditorStyle
    let issues: [ConfigIssue]
    let jump: JumpRequest?
    var onCursor: (CursorInfo) -> Void

    func makeCoordinator() -> Coordinator { Coordinator(self) }

    func makeNSView(context: Context) -> NSScrollView {
        let storage = NSTextStorage()
        let lm = NSLayoutManager()
        storage.addLayoutManager(lm)
        let tc = NSTextContainer(size: NSSize(width: 100, height: CGFloat.greatestFiniteMagnitude))
        tc.widthTracksTextView = true
        lm.addTextContainer(tc)
        let tv = CodeTextView(frame: NSRect(x: 0, y: 0, width: 100, height: 100), textContainer: tc)
        tv.minSize = NSSize(width: 0, height: 0)
        tv.maxSize = NSSize(width: CGFloat.greatestFiniteMagnitude, height: CGFloat.greatestFiniteMagnitude)
        tv.isVerticallyResizable = true
        tv.autoresizingMask = [.width]
        tv.isRichText = false
        tv.importsGraphics = false
        tv.allowsUndo = true
        // Cấu hình/mã nguồn: cấm mọi tự sửa chữ.
        tv.isAutomaticQuoteSubstitutionEnabled = false
        tv.isAutomaticDashSubstitutionEnabled = false
        tv.isAutomaticTextReplacementEnabled = false
        tv.isAutomaticSpellingCorrectionEnabled = false
        tv.isAutomaticLinkDetectionEnabled = false
        tv.isAutomaticDataDetectionEnabled = false
        tv.isAutomaticTextCompletionEnabled = false
        tv.isContinuousSpellCheckingEnabled = false
        tv.isGrammarCheckingEnabled = false
        tv.usesFindBar = true
        tv.isIncrementalSearchingEnabled = true
        tv.drawsBackground = true
        tv.backgroundColor = .textBackgroundColor
        tv.textContainerInset = NSSize(width: 6, height: 8)
        tv.delegate = context.coordinator

        let scroll = NSScrollView()
        scroll.documentView = tv
        scroll.hasVerticalScroller = true
        scroll.borderType = .noBorder
        scroll.drawsBackground = true
        let ruler = LineNumberRuler(scrollView: scroll, textView: tv)
        scroll.verticalRulerView = ruler
        scroll.hasVerticalRuler = true
        scroll.rulersVisible = true

        let c = context.coordinator
        c.tv = tv; c.ruler = ruler; c.scroll = scroll
        DispatchQueue.main.async { tv.window?.makeFirstResponder(tv) }
        return scroll
    }

    func updateNSView(_ scroll: NSScrollView, context: Context) {
        let c = context.coordinator
        c.parent = self
        guard let tv = c.tv else { return }
        var restyle = false

        if c.lastLoad != loadID {
            c.lastLoad = loadID
            c.applying = true
            tv.string = text
            tv.undoManager?.removeAllActions()
            tv.setSelectedRange(NSRange(location: 0, length: 0))
            c.applying = false
            restyle = true
        } else if tv.string != text {
            // Đổi từ ngoài (vd "Định dạng JSON"): thay cả nội dung nhưng vẫn Hoàn tác (⌘Z) được.
            let old = tv.selectedRange()
            c.applying = true
            tv.insertText(text, replacementRange: NSRange(location: 0, length: (tv.string as NSString).length))
            tv.setSelectedRange(NSRange(location: Swift.min(old.location, (text as NSString).length), length: 0))
            c.applying = false
            restyle = true
        }
        if c.lastStyle != style {
            tv.format = style.format
            tv.indentUnit = style.indentUnit
            c.applyWrap(style.wrap)
            c.ruler?.fontSize = Swift.max(10, style.fontSize - 2)
            restyle = true
        }
        if c.lastIssues != issues { restyle = true }
        if restyle {
            c.lastStyle = style; c.lastIssues = issues
            c.restyle()
            c.ruler?.refresh()
            c.updateIndex(); c.reportCursor()
        }
        if let j = jump, j.id != c.lastJump {
            c.lastJump = j.id
            let len = (tv.string as NSString).length
            let loc = Swift.min(Swift.max(j.offset, 0), len)
            let r = NSRange(location: loc, length: Swift.min(j.length, len - loc))
            tv.setSelectedRange(r)
            tv.scrollRangeToVisible(r)
            tv.showFindIndicator(for: r.length == 0 ? NSRange(location: loc, length: Swift.min(1, len - loc)) : r)
            tv.window?.makeFirstResponder(tv)
        }
    }

    final class Coordinator: NSObject, NSTextViewDelegate {
        var parent: CodeEditor
        weak var tv: CodeTextView?
        weak var ruler: LineNumberRuler?
        weak var scroll: NSScrollView?
        var lastLoad: UUID?
        var lastJump: UUID?
        var lastStyle: CodeEditorStyle?
        var lastIssues: [ConfigIssue] = []
        var applying = false
        var index = LineIndex("")
        init(_ p: CodeEditor) { parent = p }

        func updateIndex() { index = LineIndex(tv?.string ?? "") }

        func applyWrap(_ wrap: Bool) {
            guard let tv, let tc = tv.textContainer, let scroll else { return }
            if wrap {
                tv.isHorizontallyResizable = false
                tv.autoresizingMask = [.width]
                tc.widthTracksTextView = true
                tc.containerSize = NSSize(width: scroll.contentSize.width, height: CGFloat.greatestFiniteMagnitude)
                scroll.hasHorizontalScroller = false
            } else {
                tv.isHorizontallyResizable = true
                tv.autoresizingMask = []
                tc.widthTracksTextView = false
                tc.containerSize = NSSize(width: CGFloat.greatestFiniteMagnitude, height: CGFloat.greatestFiniteMagnitude)
                scroll.hasHorizontalScroller = true
            }
        }

        func textDidChange(_ n: Notification) {
            guard !applying, let tv else { return }
            parent.text = tv.string
            updateIndex()
            // Đang gõ dở tiếng Việt (Telex/VNI): đổi thuộc tính lúc này làm hỏng chuỗi đang soạn → để lần sau.
            if !tv.hasMarkedText() { restyle() }
            ruler?.refresh()
        }

        func textViewDidChangeSelection(_ n: Notification) { reportCursor() }

        func reportCursor() {
            guard let tv else { return }
            let r = tv.selectedRange()
            let lc = index.lineCol(r.location)
            let info = CursorInfo(line: lc.line, col: lc.col, selected: r.length)
            DispatchQueue.main.async { self.parent.onCursor(info) }
        }

        func restyle() {
            guard let tv, let storage = tv.textStorage else { return }
            let st = parent.style
            let font = NSFont.monospacedSystemFont(ofSize: st.fontSize, weight: .regular)
            let base: [NSAttributedString.Key: Any] = [.font: font, .foregroundColor: NSColor.textColor]
            let len = storage.length
            storage.beginEditing()
            storage.setAttributes(base, range: NSRange(location: 0, length: len))
            if st.highlight {
                for t in ConfigHighlighter.tokens(tv.string, format: st.format) where NSMaxRange(t.range) <= len && t.range.length > 0 {
                    if t.kind == .secret {
                        if st.maskSecrets {
                            storage.addAttributes([.foregroundColor: NSColor.clear, .backgroundColor: NSColor.tertiaryLabelColor.withAlphaComponent(0.35)], range: t.range)
                        }
                    } else {
                        storage.addAttribute(.foregroundColor, value: tokenColor(t.kind, st), range: t.range)
                    }
                }
            }
            for i in parent.issues {
                guard len > 0 else { break }
                var loc = Swift.min(i.offset, len - 1)
                var l = Swift.max(i.length, 1)
                if loc + l > len { l = len - loc }
                if loc < 0 { loc = 0 }
                let color: NSColor = i.severity == .error ? .systemRed : .systemOrange
                storage.addAttributes([.underlineStyle: NSUnderlineStyle.single.rawValue | NSUnderlineStyle.patternDot.rawValue, .underlineColor: color], range: NSRange(location: loc, length: l))
            }
            storage.endEditing()
            tv.typingAttributes = base
            tv.font = font
            ruler?.errorLines = Set(parent.issues.filter { $0.severity == .error }.map { $0.line })
            ruler?.warnLines = Set(parent.issues.filter { $0.severity == .warning }.map { $0.line })
        }
    }
}

#else
import UIKit

private func tokenColor(_ k: TokenKind, _ st: CodeEditorStyle) -> UIColor {
    if let m = st.syntax.colors(dark: st.dark), let hex = m[k] {
        let c = ColorMath.rgb(hex)
        return UIColor(red: c.r, green: c.g, blue: c.b, alpha: 1)
    }
    return systemTokenColor(k)
}

private func systemTokenColor(_ k: TokenKind) -> UIColor {
    switch k {
    case .comment: return .secondaryLabel
    case .key: return .systemTeal
    case .string: return .systemGreen
    case .number: return .systemOrange
    case .keyword: return .systemPurple
    case .section: return .systemIndigo
    case .anchor: return .systemPink
    case .secret: return .label
    }
}

final class CodeUITextView: UITextView {
    var format: ConfigFormat = .plain
    var indentUnit = "  "

    func apply(_ e: TextEdit) {
        if let a = position(from: beginningOfDocument, offset: e.range.location),
           let b = position(from: a, offset: e.range.length),
           let r = textRange(from: a, to: b) {
            replace(r, withText: e.replacement)
        }
        selectedRange = e.selection
    }
    @objc func tabKey() { apply(ConfigEdit.indent(text: text, selection: selectedRange, unit: indentUnit)) }
    @objc func backtabKey() { apply(ConfigEdit.outdent(text: text, selection: selectedRange, unit: indentUnit)) }
    @objc func commentKey() {
        if let p = format.commentPrefix { apply(ConfigEdit.toggleComment(text: text, selection: selectedRange, prefix: p)) }
    }
    override var keyCommands: [UIKeyCommand]? {
        let tab = UIKeyCommand(input: "\t", modifierFlags: [], action: #selector(tabKey))
        let back = UIKeyCommand(input: "\t", modifierFlags: .shift, action: #selector(backtabKey))
        let cm = UIKeyCommand(input: "/", modifierFlags: .command, action: #selector(commentKey))
        tab.wantsPriorityOverSystemBehavior = true
        back.wantsPriorityOverSystemBehavior = true
        return [tab, back, cm]
    }
    /// Chèn cặp ký tự và đặt con trỏ ở giữa.
    func insertPair(_ pair: String) {
        let loc = selectedRange.location
        insertText(pair)
        selectedRange = NSRange(location: loc + 1, length: 0)
    }
}

struct CodeEditor: UIViewRepresentable {
    @Binding var text: String
    let loadID: UUID
    let style: CodeEditorStyle
    let issues: [ConfigIssue]
    let jump: JumpRequest?
    var onCursor: (CursorInfo) -> Void

    func makeCoordinator() -> Coordinator { Coordinator(self) }

    func makeUIView(context: Context) -> CodeUITextView {
        let tv = CodeUITextView()
        tv.delegate = context.coordinator
        tv.autocorrectionType = .no
        tv.autocapitalizationType = .none
        tv.smartQuotesType = .no
        tv.smartDashesType = .no
        tv.smartInsertDeleteType = .no
        tv.spellCheckingType = .no
        tv.keyboardDismissMode = .interactive
        tv.alwaysBounceVertical = true
        tv.textContainerInset = UIEdgeInsets(top: 8, left: 6, bottom: 8, right: 6)
        tv.isFindInteractionEnabled = true
        tv.backgroundColor = .systemBackground
        tv.inputAccessoryView = context.coordinator.makeAccessory(for: tv)
        context.coordinator.tv = tv
        return tv
    }

    func updateUIView(_ tv: CodeUITextView, context: Context) {
        let c = context.coordinator
        c.parent = self
        var restyle = false
        if c.lastLoad != loadID {
            c.lastLoad = loadID
            c.applying = true
            tv.text = text
            tv.undoManager?.removeAllActions()
            tv.selectedRange = NSRange(location: 0, length: 0)
            c.applying = false
            restyle = true
        } else if tv.text != text {
            let old = tv.selectedRange
            c.applying = true
            tv.apply(TextEdit(range: NSRange(location: 0, length: (tv.text as NSString).length), replacement: text,
                              selection: NSRange(location: Swift.min(old.location, (text as NSString).length), length: 0)))
            c.applying = false
            restyle = true
        }
        if c.lastStyle != style { tv.format = style.format; tv.indentUnit = style.indentUnit; restyle = true }
        if c.lastIssues != issues { restyle = true }
        if restyle {
            c.lastStyle = style; c.lastIssues = issues
            c.restyle()
            c.updateIndex(); c.reportCursor()
        }
        if let j = jump, j.id != c.lastJump {
            c.lastJump = j.id
            let len = (tv.text as NSString).length
            let loc = Swift.min(Swift.max(j.offset, 0), len)
            let r = NSRange(location: loc, length: Swift.min(j.length, len - loc))
            tv.becomeFirstResponder()
            tv.selectedRange = r
            tv.scrollRangeToVisible(r)
        }
    }

    final class Coordinator: NSObject, UITextViewDelegate {
        var parent: CodeEditor
        weak var tv: CodeUITextView?
        var lastLoad: UUID?
        var lastJump: UUID?
        var lastStyle: CodeEditorStyle?
        var lastIssues: [ConfigIssue] = []
        var applying = false
        var index = LineIndex("")
        init(_ p: CodeEditor) { parent = p }

        func updateIndex() { index = LineIndex(tv?.text ?? "") }

        func textViewDidChange(_ textView: UITextView) {
            guard !applying else { return }
            parent.text = textView.text
            updateIndex()
            if textView.markedTextRange == nil { restyle() }
        }
        func textViewDidChangeSelection(_ textView: UITextView) { reportCursor() }

        func textView(_ textView: UITextView, shouldChangeTextIn range: NSRange, replacementText text: String) -> Bool {
            guard text == "\n", textView.markedTextRange == nil, let tv = textView as? CodeUITextView else { return true }
            let ind = ConfigEdit.newlineIndent(text: textView.text, cursor: range.location, format: tv.format, unit: tv.indentUnit)
            if ind.isEmpty { return true }
            textView.insertText("\n" + ind)
            return false
        }

        func reportCursor() {
            guard let tv else { return }
            let r = tv.selectedRange
            let lc = index.lineCol(r.location)
            let info = CursorInfo(line: lc.line, col: lc.col, selected: r.length)
            DispatchQueue.main.async { self.parent.onCursor(info) }
        }

        func restyle() {
            guard let tv else { return }
            let st = parent.style
            let font = UIFont.monospacedSystemFont(ofSize: st.fontSize, weight: .regular)
            let base: [NSAttributedString.Key: Any] = [.font: font, .foregroundColor: UIColor.label]
            let storage = tv.textStorage
            let len = storage.length
            let sel = tv.selectedRange
            storage.beginEditing()
            storage.setAttributes(base, range: NSRange(location: 0, length: len))
            if st.highlight {
                for t in ConfigHighlighter.tokens(tv.text, format: st.format) where NSMaxRange(t.range) <= len && t.range.length > 0 {
                    if t.kind == .secret {
                        if st.maskSecrets {
                            storage.addAttributes([.foregroundColor: UIColor.clear, .backgroundColor: UIColor.tertiaryLabel.withAlphaComponent(0.35)], range: t.range)
                        }
                    } else {
                        storage.addAttribute(.foregroundColor, value: tokenColor(t.kind, st), range: t.range)
                    }
                }
            }
            for i in parent.issues {
                guard len > 0 else { break }
                let loc = Swift.max(0, Swift.min(i.offset, len - 1))
                var l = Swift.max(i.length, 1)
                if loc + l > len { l = len - loc }
                let color: UIColor = i.severity == .error ? .systemRed : .systemOrange
                storage.addAttributes([.underlineStyle: NSUnderlineStyle.single.rawValue | NSUnderlineStyle.patternDot.rawValue, .underlineColor: color], range: NSRange(location: loc, length: l))
            }
            storage.endEditing()
            tv.typingAttributes = base
            tv.font = font
            tv.selectedRange = sel
        }

        /// Thanh phím phụ: Tab / Shift+Tab / ký tự hay dùng trong cấu hình / hoàn tác / tìm / ẩn phím.
        func makeAccessory(for tv: CodeUITextView) -> UIView {
            let bar = UIView(frame: CGRect(x: 0, y: 0, width: 320, height: 44))
            bar.backgroundColor = .secondarySystemBackground
            let scroll = UIScrollView(frame: bar.bounds)
            scroll.autoresizingMask = [.flexibleWidth, .flexibleHeight]
            scroll.showsHorizontalScrollIndicator = false
            let stack = UIStackView()
            stack.axis = .horizontal
            stack.spacing = 4
            stack.translatesAutoresizingMaskIntoConstraints = false
            scroll.addSubview(stack)
            NSLayoutConstraint.activate([
                stack.leadingAnchor.constraint(equalTo: scroll.contentLayoutGuide.leadingAnchor, constant: 6),
                stack.trailingAnchor.constraint(equalTo: scroll.contentLayoutGuide.trailingAnchor, constant: -6),
                stack.topAnchor.constraint(equalTo: scroll.contentLayoutGuide.topAnchor),
                stack.bottomAnchor.constraint(equalTo: scroll.contentLayoutGuide.bottomAnchor),
                stack.heightAnchor.constraint(equalTo: scroll.frameLayoutGuide.heightAnchor),
            ])
            func add(_ title: String? = nil, image: String? = nil, _ action: @escaping () -> Void) {
                var cfg = UIButton.Configuration.plain()
                if let title { var a = AttributedString(title); a.font = .monospacedSystemFont(ofSize: 17, weight: .medium); cfg.attributedTitle = a }
                if let image { cfg.image = UIImage(systemName: image) }
                cfg.contentInsets = NSDirectionalEdgeInsets(top: 6, leading: 10, bottom: 6, trailing: 10)
                let b = UIButton(configuration: cfg, primaryAction: UIAction { _ in action() })
                stack.addArrangedSubview(b)
            }
            add(image: "arrow.right.to.line") { [weak tv] in tv?.tabKey() }
            add(image: "arrow.left.to.line") { [weak tv] in tv?.backtabKey() }
            add("{ }") { [weak tv] in tv?.insertPair("{}") }
            add("[ ]") { [weak tv] in tv?.insertPair("[]") }
            add("\" \"") { [weak tv] in tv?.insertPair("\"\"") }
            add(":") { [weak tv] in tv?.insertText(":") }
            add("-") { [weak tv] in tv?.insertText("-") }
            add("=") { [weak tv] in tv?.insertText("=") }
            add("#") { [weak tv] in tv?.insertText("#") }
            add("$") { [weak tv] in tv?.insertText("$") }
            add(image: "arrow.uturn.backward") { [weak tv] in tv?.undoManager?.undo() }
            add(image: "arrow.uturn.forward") { [weak tv] in tv?.undoManager?.redo() }
            add(image: "magnifyingglass") { [weak tv] in tv?.findInteraction?.presentFindNavigator(showingReplace: true) }
            add(image: "keyboard.chevron.compact.down") { [weak tv] in tv?.resignFirstResponder() }
            bar.addSubview(scroll)
            return bar
        }
    }
}
#endif
