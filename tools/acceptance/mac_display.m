// One more display for mac_ci.py, for as long as this runs. macOS makes them up for programs that share a screen, but says nothing about how. Only for CI runners.
//   mac_display <width> <height> right|below|left      where it stands, seen from the main one
// Prints the places of both, the main one first: [[0,0,1920,1080],[1920,0,1400,900]]
#import <Cocoa/Cocoa.h>

@interface CGVirtualDisplayMode : NSObject
- (instancetype)initWithWidth:(NSUInteger)width height:(NSUInteger)height refreshRate:(double)rate;
@end
@interface CGVirtualDisplaySettings : NSObject
@property (retain, nonatomic) NSArray *modes;
@end
@interface CGVirtualDisplayDescriptor : NSObject
@property (retain, nonatomic) dispatch_queue_t queue;
@property (retain, nonatomic) NSString *name;
@property (nonatomic) unsigned int maxPixelsWide, maxPixelsHigh, serialNum, productID, vendorID;
@property (nonatomic) CGSize sizeInMillimeters;
@end
@interface CGVirtualDisplay : NSObject
@property (readonly, nonatomic) unsigned int displayID;
- (instancetype)initWithDescriptor:(CGVirtualDisplayDescriptor *)descriptor;
- (BOOL)applySettings:(CGVirtualDisplaySettings *)settings;
@end

static void rest(double seconds) { [NSRunLoop.mainRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:seconds]]; }

int main(int argc, const char **argv) {
    @autoreleasepool {
        if (argc != 4 || !getenv("CI")) return 2;
        int width = atoi(argv[1]), height = atoi(argv[2]);
        CGVirtualDisplayDescriptor *descriptor = [NSClassFromString(@"CGVirtualDisplayDescriptor") new];
        descriptor.queue = dispatch_get_main_queue();
        descriptor.name = @"Second";
        descriptor.maxPixelsWide = width;
        descriptor.maxPixelsHigh = height;
        descriptor.sizeInMillimeters = CGSizeMake(width * 0.25, height * 0.25);
        descriptor.serialNum = descriptor.productID = descriptor.vendorID = 1;
        CGVirtualDisplay *display = [[NSClassFromString(@"CGVirtualDisplay") alloc] initWithDescriptor:descriptor];
        CGVirtualDisplaySettings *settings = [NSClassFromString(@"CGVirtualDisplaySettings") new];
        settings.modes = @[[[NSClassFromString(@"CGVirtualDisplayMode") alloc] initWithWidth:width height:height refreshRate:60]];
        if (![display applySettings:settings]) return 1;
        rest(2);
        // The main one can have another size now.
        CGSize main = CGDisplayBounds(CGMainDisplayID()).size;
        BOOL isBelow = !strcmp(argv[3], "below"), isLeft = !strcmp(argv[3], "left");
        CGDisplayConfigRef config;
        CGBeginDisplayConfiguration(&config);
        CGConfigureDisplayOrigin(config, display.displayID, isBelow ? 0 : isLeft ? -width : main.width, isBelow ? main.height : isLeft ? -100 : 0);
        CGCompleteDisplayConfiguration(config, kCGConfigureForSession);
        rest(2);
        CGRect first = CGDisplayBounds(CGMainDisplayID()), second = CGDisplayBounds(display.displayID);
        printf("[[%g,%g,%g,%g],[%g,%g,%g,%g]]\n", first.origin.x, first.origin.y, first.size.width, first.size.height,
               second.origin.x, second.origin.y, second.size.width, second.size.height);
        fflush(stdout);
        [NSRunLoop.mainRunLoop run];
    }
}
