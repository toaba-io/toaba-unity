#import <Foundation/Foundation.h>

// The bytes the system can free for the app where path is, or -1 when it doesn't say.
extern "C" long long ToabaFreeSpace(const char* path)
{
    NSURL* url = [NSURL fileURLWithPath:[NSString stringWithUTF8String:path]];
    NSDictionary* values = [url resourceValuesForKeys:@[NSURLVolumeAvailableCapacityForImportantUsageKey] error:nil];
    NSNumber* free = values[NSURLVolumeAvailableCapacityForImportantUsageKey];
    return free ? free.longLongValue : -1;
}
