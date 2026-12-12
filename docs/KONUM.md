# §17 Konumlu simülasyon (TASLAK, 2026-12-01)

Durum: **taslak, kullanıcının onayında.** Onaylanınca DESIGN.md §5'in (hareket sistemi) yerine geçer. Karar: DESIGN §1 "Konumlu simülasyon". Teşhis: CLAUDE.md madde 8. Veri: `data-pipeline/08_positions.py` → `out/positions.json`.

## 17.1 Fikir

Motor gerçek bir simülasyon olur. Her şampiyonun her an haritada bir **yeri** var, yürümek **zaman** alır, olaylar bu durumdan **doğar**. Harita sadece motorun söylediğini çizer, kendi kafasından tahmin etmez.

| | Bugün | Konumlu simülasyon |
|---|---|---|
| Kim nerede | Motor bilmiyor; ekran olaylardan tahmin ediyor (`positions.ts`, `engagement.ts`, `jungle.ts`) | Motor biliyor; replay'de yazılı |
| Savaşa kim girer | Zar ve kural ("objektifte yaşayan herkes") | **Zamanında yetişen** girer, biraz geç kalan geç girer, uzaktaki hiç giremez |
| Kill | Katil ve kurban zarla seçilir, nerede oldukları önemsiz | Katil kurbanın **yanında** olmalı |
| Kule | Düzenin (§4.11) sayısıyla düşer, ekranda kimse yok | Yanında saldıran **varken** düşer |
| Yol | Ekranda A*, takım bilmiyor (rakip üsten geçebiliyor) | Motor yolu seçer; rakip üs ve ayaktaki rakip kule geçiş yolu değil |

**Değişmeyen:** "kim kazanır" hesabı. Güç ve altın (§16), K kuralları, %10-%90 sınırı, oyun planı, karar anları, mini savaş aynı. Değişen sadece *kim, nerede, ne zaman* katmanı. İlke aynı: eğlence gerçekçilikten önce, geride olanın gerçek şansı var, gerçek veri yön verir (§1).

## 17.2 Gerçek veri ne diyor (495 maç, 2.150 takım savaşı)

`08_positions.py`: timeline'daki dakikalık konumlar + kill / kule / canavar anlarındaki konumlar, aralarında doğrusal ara değer. Yürüme süresi düz çizgiyle değil, haritanın yürünebilir ızgarasında en kısa yolla (~345 birim/sn) ölçüldü.

**A. Savaşa katılım: yürüme süresi belirleyici.** Savaş başladığında savaş yerine X sn yürüme uzağında olan, yaşayan oyuncular:

| Yürüme | Oyuncu | Savaşa katıldı | Katılanın gecikmesi (medyan) |
|---|---|---|---|
| 0-10 sn | 12.166 | %95 | 5 sn |
| 10-20 sn | 5.178 | %80 | 6 sn |
| 20-30 sn | 1.526 | %36 | 12 sn |
| 30-45 sn | 954 | %8 | 14 sn |
| 45+ sn | 69 | %1 | — |

Kabaca **20 sn'ye kadar gelir, 20-30 sn arası yarı yarıya ve geç gelir, 30 sn'den uzaktaki gelmez.** Objektif savaşlarında da aynı tablo çıkıyor. Ölçümün iki zaafı var: konum dakikada bir bilindiği için yakındakiler biraz daha yakın görünüyor, ayrıca kill'e karışmadan orada duran oyuncu "katılmadı" sayılıyor. Tablo ayrıntıda değil, **eşikte** yön verir.

Haritadan örnek yürüme süreleri: mavi top dış kulesinden ejdere 36 sn, mid dış kuleden 16 sn, bot dış kuleden 15 sn, üsten 32 sn. Yani TP olmadan top laner ejder savaşlarının çoğunu kaçırır. Gerçekte de TP bu yüzden var (bkz. soru S1).

**B. Kule: neredeyse hiç kimse yokken düşmüyor.** 5.389 kulenin sadece %3'ünü minyonlar tek başına yıkmış. Yıkıldığı an kulenin 15 sn yürüme yakınında saldıran takımdan kimse olmayan kule %1. Bizde bugün kulelerin %91'inde yanında kimse yok.

**C. Rol × faz: nerede duruyorlar** (zamanın payı, ölü zaman hariç):
- 0-14 dk: koridorcular koridorunda ve koridorunun nehir ağzında (%75-90), ormancı kendi ormanında (%37-47).
- 14-25 dk: harita dağılıyor. Bot ikilisi mid'e kayıyor (mid dış + iç kule %24), top ve mid ormana ve nehre dağılıyor (tek bölge %11'i geçmiyor).
- 25+ dk: herkes zamanının ~%11-12'sini üste geçiriyor (recall, yeniden doğma), kalanı orman ve mid.

Bu tablo motorun "boşta ne yapar" kurallarının sağlama aracı olur (17.9'daki doğrulama).

## 17.3 Harita modeli: yürüme grafiği

Harita ~50 **düğümlü** bir grafik olur. Düğümler şunlar:
- **Koridorlar:** her koridorda kuleler, inhibitörler ve aralarındaki ön hat noktaları.
- **Orman:** iki ormanın 6'şar kampı ve orman girişleri.
- **Nehir:** iki nehir noktası ve yengeç.
- **Çukurlar:** ejder ile Baron/Herald çukuru.
- **Üsler:** iki üs ve fıskiye.

Kenarların **yürüme süresi** var. Süreler yürünebilir ızgaradan (`navgrid.json`) bir kez, araçla hesaplanır. Her kenarın **çizgisi** de bir kez hesaplanıp aynı dosyaya yazılır (`data/map-graph.json`). Motor ve ekran aynı dosyayı okur: motor süreyi kullanır, ekran çizgiyi çizer. Ekranda artık A* yok.

**Rakip üs kuralı:** bir takımın üs düğümleri rakip için kapalı. Rakip oradan geçerek bir yere gidemez. Sadece kuşatmada (inhibitör, nexus) o düğümlere girilir, girilen yer de bir varış noktası olur, geçiş yolu değil.

Örnek: kırmızı ADC bot'ta, Herald 40 sn sonra. Motor en kısa yolu grafikte arar. Mavi üs kapalı olduğu için yol bot nehri → mid → üst nehir olur, 30 sn. ADC zamanında yetişir. Bugünkü gibi mavi üs üzerinden 630 birimlik bir yol çıkamaz.

**Kule kuralı** (2026-12-09, §8.74): ayaktaki rakip kule de geçiş yolu değil. Kulenin düğümüne varılabilir (kuleye saldırı), ama oradan devam edilmez. Kulenin menzilinden (750 oyun birimi ≈ 30 harita birimi) geçen kenar kule ayaktayken rakibe kapalı; grafik dosyasında kenarın `towers` alanı. Kule düşünce yol açılır. Kural üs kuralından farklı olarak kuşatmada da geçerli. Yol, yürüyüşün başladığı andaki kulelere göre seçilir.

Örnek: mavi mid'de, hedef kırmızı kurtlar. Kırmızı mid dış kulesi ayaktayken yol kulenin dibinden değil nehirden geçer (mid-center → river-bot → red-wolves, ~5 sn uzun). Kule düşünce kısa yol (red-mid-0 → red-mid-f1 → red-wolves) açılır.

## 17.4 Şampiyonun durumu

Her şampiyon için motor şunları tutar:
- **Yer:** bir düğümde bekliyor, ya da A'dan B'ye yürüyor (çıkış ve varış anı biliniyor). Herhangi bir t anındaki yer hesapla bulunur, zar gerekmez.
- **Hayatta mı:** ölüyse doğma anı (§4.7). Doğunca üste belirir.
- **Görev:** şu an ne yapıyor (17.5). Görev hedef düğümü belirler; motor yolu grafikte bulur ve yürüme başlar.

Recall: 8 sn kanal, sonra üs (bugünkü gibi). Ölüm: öldüğü yerde silik kalır, üste doğar (bugünkü gibi; ama artık motor biliyor).

## 17.5 Görevler: şampiyonlar ne yapar

Her şampiyonun her an bir görevi var. Alt sistemler (koridor, orman, objektif, düzen, karar) bugün doğrudan olay üretiyor. Yeni sistemde **görev verirler**, olayı da görevin sonucu doğurur.

| Görev | Hedef | Kim verir |
|---|---|---|
| Koridor | Koridorun ön hattı | Lane fazı; sonrasında düzen (§4.11) |
| Orman turu | Sıradaki kamp | Orman programı |
| Gank | Hedef koridorun ön hattı | Orman (gank kararı) |
| Objektif | Çukur | Objektif / karar anı (ejder: savaş ya da takas) |
| Split | Yan koridorda rakip kule | Düzen 1-4 / 1-3-1, geç oyun kararı |
| Grup | Grubun koridoru | Düzen (Grup) |
| Kuşatma | Rakip inhibitör / nexus önü | Kuşatma |
| Recall | Üs | Periyot ya da düşük durum |

Öncelik: ölüm > objektif / kuşatma çağrısı > gank > düzen görevi > koridor / orman.

**Çağrı** ne demek: objektif ya da kuşatmada motor savaştan önce takıma "toplanın" der. Bunu savaştan ~30-40 sn önce yapar; bugün olaydan 22 sn önce yürüyorlar. Her şampiyon görevini bırakıp yürümeye başlar. Varış süresi o an belli olur. Splitçi çağrıyı düzenine göre duymayabilir (1-4'ün splitçisi split'te kalır).

## 17.6 Olaylar konumdan doğar

**Savaş katılımı** (objektif, nehir çatışması, kuşatma, son savaş). Savaş anında her yaşayan şampiyonun savaş yerine kalan yürüme süresi belli:
- **Yerinde / ≤ 10 sn:** savaşa baştan girer.
- **10-25 sn:** **geç** girer. Mini savaşa (§4.10 F3) varış anında katılır: ilk kill'leri kaçırır, sonrakilere girer. Veride 10-20 sn %80 katılım, gecikme 6 sn.
- **> 25 sn:** savaşa giremez. Savaş 4'e 5, 3'e 5 olur. Gelemeyen yine de bir şey yapar: koridorundaysa kule baskısı (aşağıda), yoldaysa yürümeye devam eder ya da geri döner.

Eşikler veriden (20 sn'ye kadar gelir, 30'dan uzak gelmez). Ama oyun ayarıdır, gerçeği birebir kopyalamaz. Eşikteki zar (20-30 sn: %36) yerine **sabit eşik + geç giriş** öneriyorum. Sebebi: ekranda "neden gelmedi" sorusunun cevabı görünür olsun ("38 sn uzaktaydı").

Örnek: 12:30 ejder çağrısı 11:55'te. Mavi ormancı kampta (12 sn), mid koridorda (16 sn), bot ikilisi koridorda (15 sn) → hepsi yetişir. Top koridorda, 36 sn → yetişemez. Savaş 4'e 5 başlar. Top'un rakibi de çukura gittiyse top kulesine baskı kendiliğinden doğar: koridorda bizden 1 kişi var, onlardan 0.

**Kill.** Her kill'de katil ile kurban aynı yerde. Savaş kill'leri savaştakiler arasından seçilir (bugünkü gibi, ama savaştakiler artık gerçekten orada olanlar). Gank: ormancı koridora **yürür**, kill varışta olur. Kurban o sırada recall'daysa ya da öldüyse gank boşa gider, olay da yazılmaz. Yakalanma: avcı kurbanın bulunduğu yere yürür.

**Kule.** Kule baskısı (§4.8) "düzene göre koridorda kaç kişi" yerine "kulenin düğümünde / ön hatta **gerçekten** kaç kişi" ile hesaplanır. Kule düştüğü an yanında saldıran var. Veride bu %99.

**Gerçek dışı ama bilerek** (eğlence için): savaşın sonucu yine güç + kurallardan (%10-%90). Konum sadece **kim** girdiğini belirler. Sayı üstünlüğü bugünkü K kurallarıyla güce yansır.

## 17.7 Zaman yapısı

Dakika döngüsü ve saniye sıralı iş kuyruğu (`MatchRun`) kalır. Yürüme kuyruğa iş olarak girer ("X 12:14'te çukura varır"). Yer hesaptır, zar değildir. Görev seçimlerinde zar gerekirse (gank hedefi, orman rotası) her alt sistem kendi akışını kullanır, yeni bir `Movement` akışı da eklenir (§4.1). Bu yüzden determinizm bozulmaz: aynı seed aynı maç.

## 17.8 Replay ve ekran

Replay'e görünmez bir `path` olayı girer: şampiyon, çıkış anı, varış anı ve düğüm listesi. Ekran, düğümler arasını grafik dosyasındaki hazır çizgilerle çizer, sabit hızla. Ekran artık şunları yapmaz:
- tahmin (`positions.ts`, `engagement.ts`, `jungle.ts` kalkar),
- A* (`nav.ts` sadece dizilişte, yani savaş anında çukurda yan yana durmada kalabilir),
- hızlanma (`MAX_BOOST`; motor yetişemeyeni zaten savaşa sokmuyor).

Replay sürümü artar (v2). Eski replay'ler için bkz. S2.

## 17.9 Uygulama sırası

1. ~~**Grafik:** `data/map-graph.json` üretme aracı (düğümler, süreler, çizgiler) ve onu ekranda gösteren bir kontrol çizimi.~~ → bitti (§8.70): 39 düğüm, 267 kenar, grafik / doğrudan yol ortalama 1,001.
2. ~~**Motor, sadece kayıt:** şampiyonlar görevlerine göre yürür, `path` yazılır. **Sonuçlar bit bit aynı** (parmak izi testi). Denge riski yok. Ekran `path`'i çizer; kontrol: kill / kule / savaş anında kim nerede (bu oturumdaki teşhis ölçümünün aynısı).~~ → bitti (§8.71): iz olaylardan (`Choreography`), replay v2, ekran çizer; parmak izi aynı. Not: bu adımda iz maç bittikten sonra olaylardan kurulur; 3. adımda simülasyon sırasında sorulacak (alt sistemler kim nerede, kaç sn'de varır diye bakacak).
3. ~~**Olaylar konuma bağlanır:** savaş katılımı, kill yeri, kule baskısı, gank yürüyüşü. Ardından denge turu (60.000 draft, DENGE.md). Ek doğrulama: simülasyondaki "yürüme süresi → katılım" ve "rol × faz bölge payı" tabloları, gerçek veriyle (17.2) yan yana.~~ → motor kısmı bitti (§8.72, §17.12); erken comp denge turu bitti (§8.73, DENGE.md), Pick turu bitti (§8.75: pusu kurbanın yolunda, Pick %49,4).
4. ~~**Ekranın tahmin katmanı silinir.**~~ → 2. adımda yapıldı (§8.71): ekran artık izi çiziyordu.

## 17.10 Riskler

- **Denge kayar.** Daha çok sayı dengesiz savaş olur, split ve TP'siz top laner'ın değeri değişir. Adım 3'te ölçülür; gerekirse çağrı zamanı ve eşiklerle ayarlanır.
- **Geride olanın şansı.** Konum öndeki takıma yarayabilir: önde olan objektife önce gelir. Geri dönüş araçları (yakalanma, throw, savunmada kapıda 1 ölü) korunur, adım 3'te ölçülür.
- **İş büyük.** Motor + replay sözleşmesi + ekran, birkaç oturum. Adım 2'deki "sonuç aynı" güvencesi büyük işi iki güvenli parçaya böler.

## 17.11 Sorular ve kararlar

**Kullanıcı kararı (2026-12-01): dört öneri de onaylı.** S1 → (b) top laner'da basit TP; S2 → (b) eski replay'de sadece karne; S3 → çağrı ~35 sn önce; S4 → (b) gelemeyen koridorunda kalıp kule baskısı yapar. Taslağın geri kalanı da onaylı; 1. adım (grafik) başladı.

- **S1. Teleport (TP):** gerçekte top laner ejdere TP ile gelir. Yoksa top neredeyse hiç ejder savaşına giremez (36 sn). Seçenekler: (a) TP yok (top yalnızlaşır, split güçlenir); (b) basit TP: sihirdar büyüsü olarak top laner'da (ya da istenen rolde), kendi kulesine / yanındaki takım arkadaşına ~4 sn kanal, uzun bekleme; (c) şimdi yok, adım 3'teki denge turunda bakılır. Önerim (b), top laner'a: hem gerçek hem eğlenceli ("Ornn TP ile savaşa düştü").
- **S2. Eski replay'ler** (v1, en fazla 180 gün): (a) eski oynatıcı küçük bir uyumluluk katmanı olarak kalır; (b) eski maç linki "eski sürüm, oynatılamıyor" der, sadece karne açılır. Önerim (b): oyun yayında değil, yerelde sadece test maçları var.
- **S3. Çağrı ne zaman:** objektiften kaç sn önce "toplanın"? Uzun olursa herkes yetişir (bugünkü gibi), kısa olursa uzaktaki kaçırır. Önerim: ~35 sn. Uzaktaki top (36 sn) TP'siz tam sınırda kalır; mid / bot / orman rahat yetişir.
- **S4. Gelemeyen ne yapar:** savaşa yetişemeyeceğini bilen şampiyon (a) yine yürür, savaş bitince oradadır; (b) koridorunda kalıp kule baskısı yapar (karşı taraf da çukurdaysa kule için). Önerim (b): gerçekte de böyle, ekranda da anlamlı ("top savaşa gelmedi, kuleyi aldı").

## 17.12 3. adımın ayrıntısı (Claude kararları, 2026-12-01; kullanıcının S1-S4 kararları üstüne)

**Dünya (`Engine/Movement/World.cs`):** simülasyon sırasında, zaman sırasıyla. Her şampiyonun planı (iz adımları) ve
durumu: boşta (evi: düzenin koridorunun ön hattı; ormancıda orman programı), görevde (bir düğüme git, şu ana kadar kal),
ölü, recall. Alt sistemler görev verir ("şimdi şuraya git"), dünya varış anını söyler. Boşta olan evine yürür; ev
değişince (düzen, kule düştü) yeniden yürür. Recall periyodik, yaklaşan savaşta basılmaz. İz bu dünyadan çıkar
(`Choreography` kalkar).

**Kurallar:**
- **Savaş çağrısı** (objektif, son savaş, kuşatma): savaştan 35 sn önce (S3), takvimden. Kuşatma kararı 10. saniyede
  (şartları zar atmaz), savaş 45'te. Çağrılan: iki takımın yaşayanları; ejderde takasa giden takım ve splitçi hariç.
  Yürüme süresi 25 sn'den uzun olan çağrılmaz, koridorunda kalır (S4).
- **TP (S1):** top laner, çağrıda yürüme > 25 sn ise ve TP hazırsa: 4 sn kanal, çukurun nehrine ışınlanır (ward), kalan
  yolu yürür. Bekleme 240 sn.
- **Katılım:** savaş anında varmış ya da ≤ 10 sn kalmış: baştan; 10-25 sn kalmış: geç (ilk kill'lerde yok, varınca
  girer; savaş ihtimalinde sayılır); daha uzak ya da çağrılmamış: yok (savaş 4'e 5). Arkadan kapatma: geç gelen,
  düzende çukurun öbür yan koridorundaysa (eski seçim kuralı) arkadan girer.
- **Gank:** ormancı kararı verdiği an yürür; kurban o an koridorunun ön hattında olan rakip. Kill varışta; kurban o anda
  orada değilse (öldü, recall, savaşa gitti) gank olmaz, yazılmaz. Ormancı **fırsat kollar** (§8.73): gank başlarken
  kendisi müsait değilse ya da koridorda kurban yoksa, ya da varışta kurban gitmişse 15 sn sonra yeniden bakar (en fazla
  2 kez; atan taraf aynı, koridor yeniden seçilir). İlk hâlinde 15. dk'dan önceki gank'ların %42'si kayboluyordu.
- **Kule:** kule baskısı koridorda **fiziksel olarak** bulunanlarla (ön hat ya da kule düğümü). Tutarsa oradakiler kuleye
  yürür, kule varışta düşer.
- **Koridor anlatıcısı, CS, sürpriz, split, yakalanma, istila:** "koridorunda mı" ve "orada kim var" dünyadan (eski
  `Post` + `MarkAway` kalkar). Yakalanma ve istilada avcı / savunan sadece yetişebiliyorsa (≤ olayın öncesi kadar yürüme).
- Savaş sonrası (kovala / kule) ve kararlar aynı; katılanlar savaş yerinden yürür.

**Sıra:** dünya + ölüm + ev → savaş çağrısı ve katılım → kuşatma → varlık (koridor, kule) → gank → diğerleri → TP →
testler ve denge turu (DENGE.md; kimlikler %47-53, geride olanın şansı, maç başı kill / kule sayıları gerçekle).
