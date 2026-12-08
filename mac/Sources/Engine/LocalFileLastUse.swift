import CoreServices
import Foundation

enum LocalFileLastUse {
    static func read(at url: URL) -> FileLastUse? {
        let spotlightDate = MDItemCreateWithURL(kCFAllocatorDefault, url as CFURL)
            .flatMap { MDItemCopyAttribute($0, kMDItemLastUsedDate) as? Date }
        return FileLastUse.resolve(spotlight: spotlightDate) {
            let values = try? url.resourceValues(forKeys: [.contentAccessDateKey, .contentModificationDateKey])
            return (values?.contentAccessDate, values?.contentModificationDate)
        }
    }
}
