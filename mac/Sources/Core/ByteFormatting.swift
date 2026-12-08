enum ByteFormatting {
    static func string(for bytes: Int64) -> String {
        SizeFormatter.string(for: bytes)
    }
}
