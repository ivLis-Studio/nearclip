#!/usr/bin/env python3
"""Run the simulator onboarding/pair/send UI flow against a real localhost peer."""
import argparse, base64, os, shlex, subprocess, sys, tempfile, threading, time, uuid
from pathlib import Path
ROOT=Path(__file__).resolve().parents[2]
sys.path.insert(0,str(ROOT))
from tools.interop.run import Peer,local_uri

parser=argparse.ArgumentParser();parser.add_argument('--sim',required=True);args=parser.parse_args()
cli=ROOT/'apple/NearclipKit/.build/debug/nearclip-cli'
target=os.environ.get('RUNNER_TEMP',tempfile.gettempdir())+'/ios-tests'
base=['xcodebuild','-project',str(ROOT/'apple/Nearclip.xcodeproj'),'-scheme','NearclipiOS',
    '-configuration','Debug','-destination','platform=iOS Simulator,id='+args.sim,'-derivedDataPath',target,
    'CODE_SIGNING_ALLOWED=YES','CODE_SIGN_IDENTITY=-']
subprocess.run(base+['build-for-testing'],check=True)
harness_base=base.copy();harness_base[harness_base.index('NearclipiOS')]='NearclipShareHarness'
subprocess.run(harness_base+['build'],check=True)
subprocess.run(['xcrun','simctl','boot',args.sim],check=False)
developer=Path(os.environ.get('DEVELOPER_DIR') or subprocess.check_output(['xcode-select','-p'],text=True).strip())
simulator=next((path for path in [developer/'Applications/Simulator.app',developer.parent/'Applications/Simulator.app',developer/'Applications/Device Hub.app',developer/'Applications/DeviceHub.app',developer.parent/'Applications/DeviceHub.app'] if path.exists()), developer/'Applications/Simulator.app')
if simulator.exists():
    subprocess.run(['open','-a',str(simulator),'--args','-CurrentDeviceUDID',args.sim],check=True)
else:
    print('Using headless CoreSimulator; this toolchain has no Simulator.app',flush=True)
subprocess.run(['xcrun','simctl','bootstatus',args.sim,'-b'],check=True,timeout=600)
subprocess.run(['xcrun','simctl','install',args.sim,target+'/Build/Products/Debug-iphonesimulator/NearclipShareHarness.app'],check=True)
# testWhatIsNewIn17: a picture of a QR code, and a backup of a computer that is not in the group. testWhatIsNewIn18: the picture of a page.
qr=os.path.join(tempfile.mkdtemp(),'qr.png');page_picture=os.path.join(tempfile.mkdtemp(),'page.jpg')
subprocess.run(['xcrun','swift','-'],input='''
import AppKit
import CoreImage
let filter = CIFilter(name: "CIQRCodeGenerator", parameters: ["inputMessage": Data("https://example.com/menu".utf8)])!
let code = filter.outputImage!.transformed(by: CGAffineTransform(scaleX: 12, y: 12))
let sheet = code.composited(over: CIImage(color: .white).cropped(to: code.extent.insetBy(dx: -60, dy: -60)))
try NSBitmapImageRep(ciImage: sheet).representation(using: .png, properties: [:])!.write(to: URL(fileURLWithPath: "%s"))
let page = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: 640, pixelsHigh: 336, bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: page)
NSGradient(colors: [.systemOrange, .systemPink, .systemIndigo])!.draw(in: NSRect(x: 0, y: 0, width: 640, height: 336), angle: 90)
NSColor.systemYellow.setFill()
NSBezierPath(ovalIn: NSRect(x: 420, y: 60, width: 120, height: 120)).fill()
"LISBON".draw(at: NSPoint(x: 40, y: 40), withAttributes: [.font: NSFont.boldSystemFont(ofSize: 72), .foregroundColor: NSColor.white])
try page.representation(using: .jpeg, properties: [.compressionFactor: 0.8])!.write(to: URL(fileURLWithPath: "%s"))
'''%(qr,page_picture),text=True,check=True,timeout=120)
backup=os.path.join(tempfile.mkdtemp(),'Old computer.nearclip')
old=Peer('swift',shlex.quote(str(cli))+' --platform win','Old computer')
try:
    old.send(cmd='send_text',text='Copied long ago')
    old.send(cmd='snippet',text='From the old computer')
    old.expect('snippet',lambda e:e.get('ev')=='snippet')
    old.send(cmd='backup',path=backup,password='correct horse')
    made=old.expect('backup',lambda e:e.get('ev')=='backup',timeout=60)
    assert made.get('clips')==2,made
finally:old.quit()
# Issue the short-lived pairing ticket only after compilation and simulator boot have completed.
peer=Peer('swift',shlex.quote(str(cli))+' --platform win','CI Windows PC')
try:
    history_text='History from the paired computer'
    peer.send(cmd='send_text',text=history_text)
    # testPhoneFeatures: a link, a date and a battery level, and an own copy after the phone opened the link here.
    article='https://example.com/article?id=7&utm_source=share'
    dinner='Dinner on December 31, 2027 at 7:30 PM, call 415-555-0132'
    peer.send(cmd='send_text',text=article)
    peer.send(cmd='send_text',text=dinner)
    peer.send(cmd='battery',level=64,charging=True)
    def answer():
        while peer.proc.poll() is None:
            if any(e.get('ev')=='open_request' for e in list(peer.events)):
                time.sleep(3);peer.send(cmd='send_text',text='Copied on the computer meanwhile');return
            time.sleep(.2)
    threading.Thread(target=answer,daemon=True).start()
    # testWhatIsNewIn17 asks for its items when it starts; before, they would push those of testPhoneFeatures off the screen. Later
    # it asks for a file.
    note,story,doomed='Goes into a folder','https://example.com/story','Delete this later';clip_ids={}
    letter=os.path.join(tempfile.mkdtemp(),'From the computer.txt');Path(letter).write_text('A file from the computer')
    def asked(text):
        while peer.proc.poll() is None:
            for e in list(peer.events):
                if e.get('ev')=='clip' and e.get('text')==text:return e
            time.sleep(.2)
    def seventeen():
        if not asked('testWhatIsNewIn17'):return
        peer.send(cmd='send_text',text=note,app='Notes for Windows')
        peer.send(cmd='send_text',text=story)
        peer.send(cmd='send_image',path=qr,mime='image/png')
        peer.send(cmd='send_text',text=doomed)
        while not {note,story,doomed}<=clip_ids.keys():
            before=len(peer.events);peer.send(cmd='list');time.sleep(.5)
            for e in peer.events[before:]:
                if e.get('ev')=='history':clip_ids.update((c['text'],c['id']) for c in e['clips'] if c.get('text'))
        peer.send(cmd='title',id=clip_ids[story],title='A Story Worth Reading')
        wish=asked('testWhatIsNewIn17 file')
        if wish:peer.send(cmd='send_file',path=letter,peer=wish['src'])
    threading.Thread(target=seventeen,daemon=True).start()
    # testWhatIsNewIn18 asks in the same way.
    account,trip='110-234-567890','https://example.com/lisbon'
    def eighteen():
        if not asked('testWhatIsNewIn18'):return
        peer.send(cmd='send_text',text=trip)
        peer.send(cmd='send_text',text=account)
        while not {account,trip}<=clip_ids.keys():
            before=len(peer.events);peer.send(cmd='list');time.sleep(.5)
            for e in peer.events[before:]:
                if e.get('ev')=='history':clip_ids.update((c['text'],c['id']) for c in e['clips'] if c.get('text'))
        peer.send(cmd='title',id=clip_ids[trip],title='Three Days in Lisbon')
        peer.send(cmd='link_picture',id=clip_ids[trip],data=base64.b64encode(Path(page_picture).read_bytes()).decode())
        peer.send(cmd='keywords',ids=[clip_ids[trip]],words=['Holidays'])
    threading.Thread(target=eighteen,daemon=True).start()
    # And testWhatIsNewIn19.
    project='https://github.com/ivLis-Studio/nearclip'
    def nineteen():
        if not asked('testWhatIsNewIn19'):return
        for n in range(1,13):peer.send(cmd='send_text',text=f'Stop {n} of the tour')
        peer.send(cmd='send_text',text=project)
        peer.send(cmd='send_text',text='Call me at 415-555-0199')
    threading.Thread(target=nineteen,daemon=True).start()
    # And testWhatIsNewIn110.
    def ten():
        if asked('testWhatIsNewIn110'):peer.send(cmd='send_text',text='신한은행 110-234-567890 홍길동')
    threading.Thread(target=ten,daemon=True).start()
    def months():
        if not asked('testWithALongHistory'):return
        peer.send(cmd='fill',count=9000,days=25)
        peer.send(cmd='send_text',text='There are nine thousand now')
    threading.Thread(target=months,daemon=True).start()
    # A ticket is good for ten minutes, and a busy runner can need longer until the app is there. The test reads the newest one from this file.
    link_file=Path(tempfile.mkdtemp(dir='/tmp'),'link.txt')
    def paired():return any(e.get('ev')=='paired' for e in list(peer.events))
    def ticket():
        before=len(peer.events);peer.send(cmd='ticket');deadline=time.time()+20
        while time.time()<deadline:
            made=next((e for e in list(peer.events)[before:] if e.get('ev')=='ticket'),None)
            if made:
                fresh=link_file.with_suffix('.new');fresh.write_text(local_uri(made['uri']));fresh.replace(link_file);return
            time.sleep(.1)
        raise AssertionError('no ticket')
    def tickets():
        while True:
            for _ in range(240):
                if paired() or peer.proc.poll() is not None:return
                time.sleep(1)
            ticket()
    ticket();threading.Thread(target=tickets,daemon=True).start()
    message='Nearclip simulator send validation'
    share_url='https://nearclip.invalid/share-acceptance/'+str(uuid.uuid4())
    share_text='Text from the native share-sheet host '+str(uuid.uuid4())
    env=dict(os.environ,TEST_RUNNER_NC_PAIR_LINK_FILE=str(link_file),TEST_RUNNER_NC_SEND_TEXT=message,TEST_RUNNER_NC_LANG='en',TEST_RUNNER_NC_SHARE_URL=share_url,TEST_RUNNER_NC_SHARE_TEXT=share_text,TEST_RUNNER_NC_BACKUP=backup,TEST_RUNNER_NC_CI='1')
    target=os.environ.get('RUNNER_TEMP',tempfile.gettempdir())+'/ios-tests'
    command=['xcodebuild','test-without-building','-project',str(ROOT/'apple/Nearclip.xcodeproj'),'-scheme','NearclipiOS',
        '-configuration','Debug','-destination','platform=iOS Simulator,id='+args.sim,'-derivedDataPath',target,
        '-only-testing:NearclipiOSUITests/NearclipFlowTests/testOnboardingPairSyncAndSend',
        '-only-testing:NearclipiOSUITests/NearclipFlowTests/testPhoneFeatures',
        '-only-testing:NearclipiOSUITests/NearclipFlowTests/testShareFromNativeHost',
        '-only-testing:NearclipiOSUITests/NearclipFlowTests/testWhatIsNewIn17',
        '-only-testing:NearclipiOSUITests/NearclipFlowTests/testWhatIsNewIn18',
        '-only-testing:NearclipiOSUITests/NearclipFlowTests/testWhatIsNewIn19',
        '-only-testing:NearclipiOSUITests/NearclipFlowTests/testWhatIsNewIn110',
        '-only-testing:NearclipiOSUITests/NearclipFlowTests/testWithALongHistory',
        '-parallel-testing-enabled','NO','-maximum-concurrent-test-simulator-destinations','1',
        '-test-timeouts-enabled','YES','-default-test-execution-time-allowance','300','-maximum-test-execution-time-allowance','600',
        'CODE_SIGNING_ALLOWED=YES','CODE_SIGN_IDENTITY=-']
    subprocess.run(command,env=env,check=True,timeout=2400)
    peer.expect('pairing test clip from the simulator',lambda e:e.get('ev')=='clip' and e.get('text')=='Hello from Nearclip! This is a test clip.',timeout=15)
    peer.expect('text sent from the simulator',lambda e:e.get('ev')=='clip' and e.get('text')==message,timeout=15)
    late=peer.expect('text sent right after Nearclip opened',lambda e:e.get('ev')=='clip' and e.get('text')=='testWhatIsNewIn18',timeout=15)
    assert late['live'] and late['apply'],late
    peer.expect('items copied together',lambda e:e.get('ev')=='clip' and e.get('text')==dinner+'\n'+article,timeout=15)
    assert peer.expect('link opened on the computer',lambda e:e.get('ev')=='open_request',timeout=15)['url']==article
    peer.expect('snippet from the simulator',lambda e:e.get('ev')=='clip' and e.get('text')=='See you on {date}',timeout=15)
    peer.expect('URL shared through UIKit',lambda e:e.get('ev')=='clip' and e.get('text')==share_url,timeout=15)
    peer.expect('text shared through UIKit',lambda e:e.get('ev')=='clip' and e.get('text')==share_text,timeout=15)
    peer.expect('image shared through UIKit',lambda e:e.get('ev')=='clip' and e.get('kind')=='image',timeout=15)
    peer.expect('deletion after Undo was not used',lambda e:e.get('ev')=='deleted' and e.get('id')==clip_ids[doomed],timeout=15)
    assert peer.expect('folder from the simulator',lambda e:e.get('ev')=='folder' and e.get('id')==clip_ids[note],timeout=15)['name']=='Recipes'
    rules=peer.expect('rule from the simulator',lambda e:e.get('ev')=='rules' and any(r.get('device')==peer.id for r in e.get('items',[])),timeout=15)
    assert 'file' not in next(r for r in rules['items'] if r['device']==peer.id)['kinds'],rules
    peer.expect('pinned item of the restored backup',lambda e:e.get('ev')=='clip' and e.get('text')=='From the old computer',timeout=15)
    peer.expect('keywords from the simulator',lambda e:e.get('ev')=='keywords' and e.get('id')==clip_ids[account] and e.get('words')==['Rent','Landlord','Bank'],timeout=15)
    mistake=next(e['id'] for e in peer.events if e.get('ev')=='clip' and e.get('text')=='Sent by mistake')
    peer.expect('what the simulator took back',lambda e:e.get('ev')=='taken_back' and mistake in e['ids'],timeout=15)
    rule=peer.expect('rule for a folder from the simulator',lambda e:e.get('ev')=='autofolders' and e.get('items'),timeout=15)['items'][0]
    assert (rule['folder'],rule['kinds'],rule['words'])==('Code',['link'],['github.com']),rule
    assert not any(e.get('ev')=='clip' and e.get('text')=='Copied long ago' for e in peer.events), 'a restored item that is not pinned left the phone'
    assert not any(e.get('ev')=='clip' and e.get('text')==history_text for e in peer.events), 'history copy was sent back to the paired device'
    peer.mark();peer.send(cmd='list')
    listed=peer.expect('history',lambda e:e.get('ev')=='history',timeout=15)['clips']
    assert any(c.get('text')==project and c.get('folder')=='Code' for c in listed),'the link did not go into the folder'
    print('PASS simulator UI, persisted per-device controls, URL/text/image share extension and real peer delivery',flush=True)
finally:
    peer.quit()
    # Extension logs contain only provider type metadata added in Debug, not clipboard payloads.
    with open('/tmp/nearclip-share-debug.log','w') as output:
        try:
            subprocess.run(['xcrun','simctl','spawn',args.sim,'log','show','--style','compact','--last','15m',
                            '--predicate','process == "NearclipShare"'],stdout=output,stderr=subprocess.STDOUT,timeout=30)
        except subprocess.TimeoutExpired:pass
