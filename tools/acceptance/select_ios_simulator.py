#!/usr/bin/env python3
"""Choose a conventional iPhone on the runtime matching the selected Xcode simulator SDK."""
import json,subprocess,sys
sdk=subprocess.check_output(['xcrun','--sdk','iphonesimulator','--show-sdk-version'],text=True).strip()
runtime='com.apple.CoreSimulator.SimRuntime.iOS-'+sdk.replace('.','-')
devices=json.loads(subprocess.check_output(['xcrun','simctl','list','devices','available','--json'],text=True))['devices']
# Use the oldest installed stable runtime in this SDK's major version. This is also a useful
# compatibility baseline; on this image the newest runtime stalls in Apple's CoreLocation migration.
# A runtime that is only for one model has the name of that model in it, and it is not one of these.
def version(key):
    parts=key.rsplit('.iOS-',1)[-1].split('-')
    return tuple(map(int,parts)) if all(part.isdigit() for part in parts) else None
candidates=[key for key in devices if (version(key) or (0,))[0]==int(sdk.split('.')[0])]
if not candidates:raise RuntimeError('No simulator runtime for selected SDK '+sdk+' in '+', '.join(devices))
runtime=min(candidates,key=version)
print('Selected SDK '+sdk+'; runtime '+runtime,file=sys.stderr)
available=[device for device in devices[runtime] if device.get('isAvailable')]
for name in ['iPhone 17 Pro','iPhone 17','iPhone 18 Pro','iPhone 18','iPhone 16 Pro','iPhone 16']:
    for device in available:
        if device['name']==name:print(device['udid']);raise SystemExit()
raise RuntimeError('No conventional iPhone in matching runtime '+runtime+', only '+', '.join(device['name'] for device in available))
