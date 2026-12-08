import AppKit

final class DiskUsageOutlineCell: NSTableCellView {
    private let label = NSTextField(labelWithString: "")
    private let progress: DiskUsagePercentBar?
    private static let cautionIcon = NSImage(
        systemSymbolName: "exclamationmark.triangle", accessibilityDescription: "Caution"
    )
    private static let dangerIcon = NSImage(
        systemSymbolName: "exclamationmark.octagon", accessibilityDescription: "Danger"
    )

    init(column: DiskUsageOutlineColumn) {
        progress = column == .percent ? DiskUsagePercentBar() : nil
        super.init(frame: .zero)
        identifier = column.identifier
        label.textColor = NSColor(ForestTheme.text)
        label.font = .systemFont(ofSize: ForestTheme.tableFontSize)

        let content = NSStackView()
        content.orientation = .horizontal
        content.alignment = .centerY
        content.spacing = 5
        content.translatesAutoresizingMaskIntoConstraints = false
        addSubview(content)

        if column == .name || column == .risk {
            let icon = NSImageView()
            icon.imageScaling = .scaleProportionallyDown
            content.addArrangedSubview(icon)
            imageView = icon
            NSLayoutConstraint.activate([
                icon.widthAnchor.constraint(equalToConstant: 16),
                icon.heightAnchor.constraint(equalToConstant: 16),
            ])
        }

        if let progress {
            content.addArrangedSubview(progress)
            progress.widthAnchor.constraint(greaterThanOrEqualToConstant: 30).isActive = true
            progress.heightAnchor.constraint(equalToConstant: 6).isActive = true
            label.setContentCompressionResistancePriority(.required, for: .horizontal)
        }

        if column == .risk {
            NSLayoutConstraint.activate([
                content.centerXAnchor.constraint(equalTo: centerXAnchor),
                content.centerYAnchor.constraint(equalTo: centerYAnchor),
            ])
        } else {
            label.lineBreakMode = .byTruncatingTail
            label.maximumNumberOfLines = 1
            if column != .name && column != .modified {
                label.alignment = .right
                label.font = .monospacedDigitSystemFont(ofSize: ForestTheme.tableFontSize, weight: .regular)
            }
            content.addArrangedSubview(label)
            textField = label

            NSLayoutConstraint.activate([
                content.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 3),
                content.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -3),
                content.centerYAnchor.constraint(equalTo: centerYAnchor),
            ])
        }
    }

    required init?(coder: NSCoder) {
        fatalError("init(coder:) has not been implemented")
    }

    func update(item: DiskUsageOutlineItem, column: DiskUsageOutlineColumn, sizeMode: DiskUsageSizeMode) {
        let node = item.node
        switch column {
        case .name:
            let name = node.name.isEmpty ? node.url.path : node.name
            label.stringValue = node.isAccessible ? name : "\(name) (skipped: needs permission)"
            toolTip = node.isAccessible ? node.url.path : "\(node.url.path) (skipped: needs permission)"
            imageView?.image = node.isAccessible
                ? NSWorkspace.shared.icon(forFile: node.url.path)
                : NSImage(systemSymbolName: "lock", accessibilityDescription: "Skipped: needs permission")
        case .risk:
            let risk = item.deleteRisk
            toolTip = risk.reason
            setAccessibilityLabel("\(risk.level.title). \(risk.reason)")
            switch risk.level {
            case .safe:
                imageView?.image = nil
            case .caution:
                imageView?.image = Self.cautionIcon
                imageView?.contentTintColor = NSColor(ForestTheme.amber)
            case .danger:
                imageView?.image = Self.dangerIcon
                imageView?.contentTintColor = NSColor(ForestTheme.danger)
            }
        case .size:
            label.stringValue = SizeFormatter.string(for: sizeMode.bytes(in: node))
        case .alternateSize:
            label.stringValue = SizeFormatter.string(for: sizeMode.alternate.bytes(in: node))
        case .percent:
            let bytes = sizeMode.bytes(in: node)
            let parentBytes = item.parent.map { sizeMode.bytes(in: $0.node) } ?? bytes
            let percent = PercentFormatter.string(for: bytes, of: parentBytes)
            label.stringValue = percent
            progress?.fraction = PercentFormatter.fraction(for: bytes, of: parentBytes)
        case .items:
            label.stringValue = (node.fileCount + node.folderCount).formatted()
        case .modified:
            label.stringValue = node.modifiedDate?.formatted(date: .abbreviated, time: .shortened) ?? "—"
        }
    }
}
