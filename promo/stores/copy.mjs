// The claims on the pictures of the stores, written for each language and with the line breaks set by hand. They are the words of the film.
//   here     copy there, paste here: "there" is the device the visitor of this store has most likely as well
//   photo    a picture gets from the phone to the computer
//   code     a verification code is typed into the browser with one click
//   table    a row of a table goes into a form, cell by cell
//   search   "yesterday phone" finds it
//   folders  what is copied sorts itself
//   oops     what was sent by mistake is taken back
//   qr       one code connects
//   secret   there is no server, and nobody on the way can read anything
// sub is the line under the claim, for somebody who only sees the pictures: { apple, all } where the App Store needs other words than the others.
// The App Store never names other systems (guideline 2.3.10): its series only use here.mac and here.iphone.
export const COPY = {
  ko: {
    here: { mac: ["Mac에서 복사,", "여기서 붙여넣기."], iphone: ["iPhone에서 복사,", "여기서 붙여넣기."], pc: ["PC에서 복사,", "여기서 붙여넣기."] },
    photo: ["케이블", "찾지 마세요."], code: ["외우지", "마세요."], table: ["옮겨 적지", "마세요."], search: ["기억하지", "마세요."], folders: ["정리하지", "마세요."], oops: ["당황하지", "마세요."], qr: ["이것만", "찍으세요."], secret: ["중간에선", "아무도 못 봅니다."],
    sub: {
      here: ["복사하면 바로 와 있어요.", "계정도, 서버도 없이."],
      photo: { apple: ["iPhone 사진이", "Mac 클립보드로 바로."], all: ["휴대폰 사진이", "컴퓨터 클립보드로 바로."] },
      code: ["휴대폰에 온 인증번호를", "클릭 한 번으로 입력."],
      table: ["표의 칸을 나눠서", "하나씩 차례로 붙여넣기."],
      search: ["‘어제 전화번호’라고 쓰면", "찾아줘요."],
      folders: ["규칙을 정하면", "저절로 폴더에 들어가요."],
      oops: ["잘못 보낸 건", "모든 기기에서 거둬요."],
      qr: ["설치부터 연결까지", "QR 코드 하나로."],
      secret: ["내 기기끼리 직접,", "종단 간 암호화."],
    },
    form: ["이름", "연락처", "이메일"],
    line: ["여기서 복사하고,", "저기서 붙여넣기."],
  },
  en: {
    here: { mac: ["Copy on the Mac.", "Paste here."], iphone: ["Copy on iPhone.", "Paste here."], pc: ["Copy on the PC.", "Paste here."] },
    photo: ["Don’t hunt", "for a cable."], code: ["Don’t", "memorize."], table: ["Don’t", "retype."], search: ["Don’t try to", "remember."], folders: ["Don’t", "tidy up."], oops: ["Don’t", "panic."], qr: ["Just", "scan this."], secret: ["Nobody in between", "can read it."],
    sub: {
      here: ["It’s there right away.", "No account, no server."],
      photo: { apple: ["Photos go from iPhone straight", "to your Mac’s clipboard."], all: ["Photos go from your phone", "straight to your PC’s clipboard."] },
      code: ["The code on your phone,", "typed in with one click."],
      table: ["Cells of a table,", "pasted one after another."],
      search: ["Type “yesterday phone”", "and there it is."],
      folders: ["Set a rule, and folders", "fill themselves."],
      oops: ["Take it back", "from every device."],
      qr: ["One code, from the install", "to the connection."],
      secret: ["Straight between your devices,", "end-to-end encrypted."],
    },
    form: ["Name", "Phone", "Email"],
    line: ["Copy here.", "Paste there."],
  },
  ja: {
    here: { mac: ["Macでコピーして、", "ここでペースト。"], iphone: ["iPhoneでコピーして、", "ここでペースト。"], pc: ["パソコンでコピーして、", "ここで貼り付け。"], macPaste: ["Macでコピーして、", "ここで貼り付け。"] },
    photo: ["もうケーブルは", "探さない。"], code: ["もう暗記", "しない。"], table: ["もう", "打ち直さない。"], search: ["もう覚えて", "おかない。"], folders: ["もう", "片づけない。"], oops: ["もう", "慌てない。"], qr: ["カメラを", "かざすだけ。"], secret: ["途中では、", "誰にも読めない。"],
    sub: {
      here: ["コピーすると、もう届いています。", "アカウントもサーバーも不要です。"],
      photo: { apple: ["iPhoneの写真が、そのまま", "Macのクリップボードへ。"], all: ["スマホの写真が、そのまま", "パソコンのクリップボードへ。"] },
      code: ["スマホに届いた確認コードを、", "ワンクリックで入力。"],
      table: { apple: ["表のセルを分けて、", "ひとつずつ順番にペースト。"], all: ["表のセルを分けて、", "ひとつずつ順番に貼り付け。"] },
      search: ["「昨日 電話番号」と入力すれば、", "すぐに見つかります。"],
      folders: ["ルールを決めれば、", "自動でフォルダに入ります。"],
      oops: ["間違えて送ったものは、すべての", "デバイスから取り消せます。"],
      qr: ["インストールから接続まで、", "QRコードひとつで。"],
      secret: ["自分のデバイス同士で直接、", "エンドツーエンドで暗号化。"],
    },
    form: ["お名前", "電話番号", "メール"],
    line: ["ここでコピーして、", "あちらでペースト。"], linePaste: ["ここでコピーして、", "あちらで貼り付け。"],
  },
  "zh-Hans": {
    here: { mac: ["Mac 上复制，", "这里粘贴。"], iphone: ["iPhone 上复制，", "这里粘贴。"], pc: ["电脑上复制，", "这里粘贴。"] },
    photo: ["别再找", "数据线了。"], code: ["别再背", "验证码了。"], table: ["别再", "照着抄了。"], search: ["别再", "费劲想了。"], folders: ["别再", "动手整理了。"], oops: ["发错了？", "别慌。"], qr: ["扫一下", "就好。"], secret: ["中途", "谁也看不到。"],
    sub: {
      here: ["复制后马上就到。", "不用账号，也没有服务器。"],
      photo: { apple: ["iPhone 上的照片，", "直接进入 Mac 的剪贴板。"], all: ["手机里的照片，", "直接进入电脑的剪贴板。"] },
      code: ["手机收到的验证码，", "点一下就填好。"],
      table: ["把表格拆成单元格，", "一个接一个依次粘贴。"],
      search: ["输入“昨天 电话”，", "马上就能找到。"],
      folders: ["定好规则，", "内容会自动进入文件夹。"],
      oops: ["发错的内容，", "可以从所有设备撤回。"],
      qr: ["从安装到连接，", "只要一个二维码。"],
      secret: ["设备之间直接传输，", "端到端加密。"],
    },
    form: ["姓名", "电话", "邮箱"],
    line: ["这边复制，", "那边粘贴。"],
  },
  "zh-Hant": {
    here: { mac: ["在 Mac 複製，", "在這裡貼上。"], iphone: ["在 iPhone 複製，", "在這裡貼上。"], pc: ["在電腦複製，", "在這裡貼上。"] },
    photo: ["別再找", "傳輸線了。"], code: ["別再背", "驗證碼了。"], table: ["別再", "照著抄了。"], search: ["別再", "努力回想了。"], folders: ["別再", "動手整理了。"], oops: ["傳錯了？", "別慌。"], qr: ["掃一下", "就好。"], secret: ["途中", "誰也看不到。"],
    sub: {
      here: ["複製後馬上就到。", "不用帳號，也沒有伺服器。"],
      photo: { apple: ["iPhone 的照片，", "直接進到 Mac 的剪貼簿。"], all: ["手機裡的照片，", "直接進到電腦的剪貼簿。"] },
      code: ["手機收到的驗證碼，", "按一下就填好。"],
      table: ["把表格拆成儲存格，", "一個接一個依序貼上。"],
      search: ["輸入「昨天 電話」，", "馬上就能找到。"],
      folders: ["訂好規則，", "內容會自動進到檔案夾。"],
      oops: ["傳錯的內容，", "可以從所有裝置收回。"],
      qr: ["從安裝到連線，", "只要一個 QR 碼。"],
      secret: ["裝置之間直接傳送，", "端對端加密。"],
    },
    form: ["姓名", "電話", "電子郵件"],
    line: ["這裡複製，", "那裡貼上。"],
  },
  es: {
    here: { mac: ["Copia en tu Mac.", "Pega aquí."], iphone: ["Copia en tu iPhone.", "Pega aquí."], pc: ["Copia en tu PC.", "Pega aquí."] },
    photo: ["No busques", "el cable."], code: ["No lo", "memorices."], table: ["No lo", "reescribas."], search: ["No hagas", "memoria."], folders: ["No ordenes", "nada."], oops: ["Que no cunda", "el pánico."], qr: ["Solo", "escanea esto."], secret: ["Nadie por el camino", "puede leerlo."],
    sub: {
      here: ["Llega al momento.", "Sin cuenta y sin servidor."],
      photo: { apple: ["Las fotos del iPhone, directas", "al portapapeles del Mac."], all: ["Las fotos del teléfono, directas", "al portapapeles del PC."] },
      code: ["El código que llega al teléfono,", "escrito con un solo clic."],
      table: ["Las celdas de una tabla,", "pegadas una tras otra."],
      search: ["Escribe «ayer teléfono»", "y aparece."],
      folders: ["Pon una regla y las carpetas", "se llenan solas."],
      oops: ["¿Enviado por error? Retíralo", "de todos los dispositivos."],
      qr: ["De la instalación a la conexión,", "con un solo código."],
      secret: ["Directo entre tus dispositivos,", "cifrado de extremo a extremo."],
    },
    form: ["Nombre", "Teléfono", "Correo"],
    line: ["Copia aquí.", "Pega allí."],
  },
  de: {
    here: { mac: ["Am Mac kopieren.", "Hier einsetzen."], iphone: ["Am iPhone kopieren.", "Hier einsetzen."], pc: ["Am PC kopieren.", "Hier einfügen."], macPaste: ["Am Mac kopieren.", "Hier einfügen."] },
    photo: ["Such kein", "Kabel."], code: ["Merk dir", "nichts."], table: ["Tipp nichts", "ab."], search: ["Vergiss", "ruhig alles."], folders: ["Räum nicht", "auf."], oops: ["Keine", "Panik."], qr: ["Nur das", "scannen."], secret: ["Unterwegs kann", "niemand mitlesen."],
    sub: {
      here: ["Sofort da.", "Ohne Konto, ohne Server."],
      photo: { apple: ["Fotos vom iPhone landen direkt", "in der Zwischenablage des Mac."], all: ["Fotos vom Handy landen direkt", "in der Zwischenablage des PCs."] },
      code: ["Der Code vom Handy,", "mit einem Klick eingetippt."],
      table: { apple: ["Zellen einer Tabelle,", "der Reihe nach eingesetzt."], all: ["Zellen einer Tabelle,", "der Reihe nach eingefügt."] },
      search: ["„Telefonnummer gestern“ tippen,", "und schon ist sie da."],
      folders: ["Eine Regel genügt, und Ordner", "füllen sich von selbst."],
      oops: ["Aus Versehen gesendet? Hol es", "von allen Geräten zurück."],
      qr: ["Vom Installieren bis zum", "Verbinden: ein einziger Code."],
      secret: ["Direkt zwischen deinen Geräten,", "Ende-zu-Ende-verschlüsselt."],
    },
    form: ["Name", "Telefon", "E-Mail"],
    line: ["Hier kopieren.", "Dort einfügen."],
  },
};
