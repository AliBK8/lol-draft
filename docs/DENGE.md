# Denge ve ölçümler (§9, §16.13)

Tasarım dokümanının parçası; harita ve ilkeler: [DESIGN.md](DESIGN.md). Bölüm numaraları (§) bütün dosyalarda ortaktır. Ekonomi v2 kuralları: [EKONOMI-V2.md](EKONOMI-V2.md).

---

## 9. Denge

**Prototip v2 ölçümü** (aynı draft, 1000 maç):

| Ölçüm | Değer |
|---|---|
| Mavi (erken comp) kazanma | %50 |
| Kuşatmayla erken biten maçlar | %40 (%99'u Mavi) |
| Uzayan maçlarda Mavi kazanma | %17 |
| Ortalama süre | 29,6 dk |
| Maç başı kill | ~22 |
| Maç başı throw | ~0,23 |
| Maç başı nehir çatışması | ~2,7 |
| Puanda önde olanın kaybettiği maç | %7 |

**C# motoru, güncel kurallar** (zaman çizelgesi, kule = fırsat, aralıklı/eşitsiz nehir çatışması, ejder ruhu/Elder), seed 0-999: Mavi %53,8; kuşatmayla biten %40,5 (%100 Mavi); uzayan maçlarda Mavi %22,7; ortalama 29,6 dk; maç başı 20,6 kill, 0,23 throw, 2,7 nehir çatışması, 4,5 kule; ruhu alan %65,9 kazanıyor.

**C# motoru, prototip portu anı (`6ee7999`), seed 0-999:** prototiple olay olay birebir aynı (V8 ile .NET'in `Math.Log/Cos` son bit farkı yüzünden toplam puan 15. basamakta değişebilir, hiçbir olayı etkilemiyor). Mavi %53,3; kuşatmayla biten %40,5 (%99 Mavi); uzayan maçlarda Mavi %22; ortalama 29,6 dk; maç başı 21,8 kill, 0,24 throw, 2,7 nehir çatışması.

**Hedefler:**
- Belirgin şekilde iyi bir draft tek maçta %60-65, bo3'te ~%70 kazansın.
- Ortalama maç 25-32 dk, maç başı 15-30 kill.
- Erken comp'un maçların %30-45'ini 35. dk'dan önce bitirmesi.

**Ayar düğmeleri:** koridor katsayısı (0.1), gürültü σ (0.8), savaş paydası (15), puan etkisi (0.2), kuşatma eşiği (45), objektif değerleri, anlatıcı eşikleri.

**Denge aracı** (`tools/LolDraft.Balance`):
```
dotnet run --project tools/LolDraft.Balance -c Release -- --drafts 10000 --seed 1 [--champions havuz.json]
```
- Havuz §16.2 biçiminde JSON (`roles`: top, jg, mid, adc, sup); varsayılan `data/champions.json`: oyunun 40 şampiyonu (faz C), oyunla aynı okuyucu (`ChampionFile`). Eski `sample-champions.json` (prototipin 10'u + 10 arketip) faz C'de kaldırıldı; faz B ölçümleri onunla.
- Rastgele draft (her rolde iki takıma farklı şampiyon). Her draft **ayna** oynanır: A Mavi/B Kırmızı, sonra yer değiştirip aynı seed. Draft etkisi iki tarafa eşit dağılır; Mavi'nin %50'den sapması saf taraf etkisidir.
- Rapor: genel ölçümler (§9 ve §16.12 hedefleriyle yan yana), **ekonomi** (14. dk CS, 15. dk takım altın farkı, shutdown ve yakalanma sayısı/ödülü), **altın farkı → kazanma tablosu** (10/15/20. dk × fark dilimi 0-1.499 / 1.500-2.999 / 3.000-4.999 / 5.000+; o dakikaya ulaşan maçlar), güç ve sinerji farkına göre kazanma, belirgin erken comp (ve 14. dk 3.000+ geride kalan scale comp'un kurtarma oranı), bitiş dakikası dağılımı, şampiyon kazanma oranları (%95 hata payıyla). Eski "maç sonu puanda önde olan kaybetti" kalktı (puan artık karar vermiyor). Motoru sadece public sözleşmeden (`MatchEngine`) kullanır; aynı `--seed` aynı raporu verir. 10.000 draft (20.000 maç) ~8 sn.

**İlk ölçüm (örnek havuz, 10.000 draft)** ve geçici deneyler (değiştir → ölç → geri al):

| Ölçüm | Şu an | A | B (sinerji d'den çık) | B2 (sinerji d'de ×0,5) | Kuşatma 35 | A+B2+kuşatma 30 | Hedef |
|---|---|---|---|---|---|---|---|
| Mavi (saf taraf) | %54,2 | %50,5 | %54,4 | %54,3 | %55,0 | %50,6 | ~%50 |
| Ortalama süre | 33,7 | 33,7 | 33,8 | 33,7 | 32,4 | 31,7 | 25-32 |
| Kuşatmayla biten | %16,9 | %15,9 | %15,2 | %15,8 | %28,3 | %34,2 | — |
| Sinerji farkı 5'te iyi olan | %69,3 | %69,0 | %56,2 | %63,4 | %70,0 | %63,2 | %60-65 |
| Erken comp kazanıyor | %41,5 | %40,9 | %42,5 | %42,0 | %45,6 | %49,5 | — |
| Erken comp 35'ten önce bitiriyor | %15,4 | %14,4 | %15,1 | %15,2 | %24,0 | %29,7 | %30-45 |

- **A:** koridor matchup sabitleri (top +0,1, mid +0,05) her zaman Mavi'ye ekleniyordu → taraf kayırması %54. Sıfırlayınca %50,5; başka hiçbir şeyi değiştirmiyor. Matchup ileride şampiyon ikilisinden (veriden, iki yönlü) gelmeli.
- **B/B2:** sinerji iki kez sayılıyor (toplam puanda ve takım savaşı `d`'sinde ayrıca). Tamamen tek sayım etkisini fazla zayıflatıyor; `d`'de ×0,5 hedefe oturuyor.
- **Kuşatma eşiği:** rastgele draft'larda farklar prototip takımlarındaki kadar uç değil, 45 puana nadiren ulaşılıyor; maçların %83'ü 35. dakikaya gidiyor.

---

### 16.13 Uygulama sırası
Her adım: kod → testler → denge aracıyla kısa ölçüm → bir sonraki adım. Sayılar (ağırlıklar, eşikler) adımlar boyunca taslak kalır; asıl ayar faz D'de yapılır.

**Faz A — Ekonomi (puan → altın)**
1. ~~Altın defteri: başlangıç, pasif gelir (sadece yaşarken), kill/asist/plaka/kule/objektif altını, dakika kareleri. Henüz güce bağlı değil, yan kayıt; mevcut davranış ve testler değişmez.~~ (bitti: `GoldLedger`, `MatchRun.Gold.cs`, `GoldFrame`; maç akışı birebir aynı)
2. ~~Koridor farmı: CS kuralı (16.4), ezilen CS kaçırır, koridorda olmayan kesemez; support item'ı.~~ (bitti: `MatchRun.Farm.cs`, karelerde CS; maç akışı birebir aynı)
3. ~~Yumuşak güç eğrisi + `G_eff`: savaş ve koridor ihtimalleri altından hesaplanır. Büyük geçiş: matchup sabitleri ve ikinci sinerji sayımı kalkar, testler güncellenir.~~ (bitti) Koridor Δ, orman/gank, nehir çatışması, takım savaşı `G_eff` kullanıyor; `0,2 × puan` ve `0,1 × puan` kalktı, sinerji d'de tek kez (kurallar gelince kalkacak); CS anlatımı gerçek CS farkına (≥ 15, olay metninde sayılar). Kuşatma eşiği ve ×1,25 hâlâ puanla (adım 4, 6). Ölçüm (10.000 draft): Mavi %54,2 → %50,6; sinerji 5 farkta %67, 7'de %72 (değişmedi, adım 9); erken comp %42,8 kazanıyor, %17,5'ini 35'ten önce bitiriyor; süre 33,3 dk. Eşit draft'ta 1.500+ altın önde olan objektif savaşının %55,7'sini kazanıyor (altın etkisi kapalıyken %50,6): altının etkisi şimdilik küçük, faz D'de veriyle büyütülecek. Motor artık prototiple birebir değil.
4. ~~Shutdown ödülü.~~ (bitti; objektiflerdeki ×1,25 kalktı) Ölçüm (5.000 maç, ödüllü / ödülsüz): eşit draft'ta 15. dk 1.500+ önde olan %62,0 / %62,8, 5.000+ önde olan %71,9 / %72,6 kazanıyor; erken vs scale'de 5.000+ önde %60,2 / %60,6. Maç başı ~3 shutdown, ~1.200 ödül altını. Sonra ödül büyütüldü (0,3 + zaman çarpanı, yukarıdaki formül): maç başı ~6 shutdown, ortalama ~500, ~3.250 ödül altını; ama eşit draft'ta 1.500+ önde olan hâlâ %60,4, 5.000+ önde olan %70,7 kazanıyor. **Ödülü 3 katına çıkarmak geri dönüşü ancak ~2 puan artırdı: darboğaz ödül değil, altının savaşa etkisi (s, r).** Faz D'de önce o ayarlanacak.
5. ~~Yakalanma (16.9).~~ (bitti; ölçüm 16.9'da)
6. ~~Kuşatma v2 (altın farkı + kuleler), throw'un ödülle kapanması, Baron/Elder buff'ları.~~ (bitti; ölçüm 16.10'da)
7. ~~Denge aracı altına geçer → ara ölçüm (ayna ~%50, süre, geri dönüş oranı).~~ (bitti) **Faz A sonu ölçümü** (10.000 draft): Mavi %49,5; süre 29,3 dk; %52,7 kuşatmayla bitiyor; kill 21,9; ruhu alan %69,3; 14. dk CS 102; 15. dk ort. takım farkı 3.228; maç başı 6,3 shutdown (ort. 509), 0,49 yakalanma (ort. 679). 15. dk'da önde olan: 0-1.499 → %53, 1.500-2.999 → %60, 3.000-4.999 → %69, 5.000+ → %80 (hedef 3.000+ %70-80 ✓). Erken comp %47,3 kazanıyor, %32,6'sını 35'ten önce bitiriyor ✓; 14. dk 3.000+ geride scale comp %33,6 kurtarıyor ✓ (%25-35). Açık: sinerji 5 farkta %66, 7'de %72 (faz B kurallarıyla), 20. dk bitiş birikmesi %15 (faz D).

**Faz B — Şampiyon modeli v2 ve kurallar**
8. ~~`ChampionProfile` v2 (range, sınıf, econ, etiketler) + `sample-champions.json`.~~ (bitti; 16.2 "Uygulama") Hemen devreye girenler: `s` econ'dan (16.5), yakalanmada `pick`/`mob` (16.9). Kurallar henüz yok, eski sinerji `Tags` üzerinden. Ölçüm (10.000 draft, faz A sonu → adım 8): Mavi %49,5 → %50,2; süre 29,3 → 29,8 dk; kuşatmayla biten %52,7 → %49,2; yakalanma 0,49 → 0,69; 15. dk 3.000-4.999 önde %69 → %67, 5.000+ %80 → %78; erken comp %47,3 → %46,2 kazanıyor, %32,6 → %29,7'sini 35'ten önce bitiriyor (hedefin hemen altında); geride scale comp %33,6 → %36,3 kurtarıyor (hedefin hemen üstünde); 20. dk birikmesi %15 → %12,4. Beklenen yön: econ 3 taşıyıcılar öndeyken daha güçlü, econ 0 destek/tank altından az etkileniyor, pick'li takımlar daha çok yakalıyor → geri dönüş biraz arttı. Sinerji 5 farkta %67, 7'de %73 (adım 9'da kalkacak).
9. Koridor kuralları (K1-K4), sonra takım kuralları (K5-K13); her kural kendi testiyle.
   - ~~9a: K1-K4~~ (bitti; 16.8 "Uygulama"). Ölçüm (10.000 draft, adım 8 → 9a): Mavi %50,2 → %50,3; süre 29,8 → 29,7; erken comp %46,2 → %46,7 kazanıyor, 35'ten önce %29,7 → %30,9; scale comp kurtarıyor %36,3 → %36,7. Genel tablo neredeyse aynı: koridor kuralları küçük (+0,1-0,3/dk, gürültü σ 0,8) ve örnek havuzda K1 sadece ortada çalışıyor (üstte ranged şampiyon yok). Şampiyon bazında: Büyücü Destek %47,1 → %45,9 (K4'e açık), Roam Mid %43,5 → %44,4 (K3). Motor testi: eşit draft'ta Mavi üstü range'e çevirmek (karşısı mesafe kapatamayan melee) 14. dk'da ortalama 5+ CS fark açıyor. Kural etkisinin ayrıntılı ölçümü adım 11'de (denge aracında kural raporu).
   - ~~9b: K5-K11, K13 (eski tek sinerji puanı kalkar).~~ (bitti; 16.8 "Uygulama") Ölçüm (10.000 draft, 9a → 9b): Mavi %50,3; süre 29,7 → 29,6; erken comp %46,7 → %48,4 kazanıyor, %30,9 → %32,9'unu 35'ten önce bitiriyor ✓; scale comp kurtarıyor %36,7 → %34,3 ✓ (ilk kez hedefte); 15. dk 3.000-4.999 önde %68, 5.000+ %79 ✓; sınıra takılan savaş %2,7 → %5,0. **Kural farkı → kazanma** eğrisi düzgün ve tekdüze: 2 → %56, 4 → %62,5, 6 → %67,5, 8 → %73, 10 → %77, 12+ → %80-90. Hedef (belirgin iyi draft %60-65, en iyisi ≤ %70) fark ~4-6'da tutuyor ama uç draft'lar (fark 8+, maçların ~%7'si) fazla kazanıyor: cezalar üst üste biniyor (frontline yok −4, tek tip hasar −2, korumasız taşıyıcıya dive +3...). Şampiyonlar: engage tank'lar önde (Leona %57, Sejuani %56, Tank Top %55: hem `en` hem `fl` ödülleniyor, K5 + K10), Büyücü Destek %37,6 (fl/en/peel 0 → K10, K4, K5'e açık). Faz D adayları: kural toplamına tavan (ör. ±8) ya da ağırlıkları küçültme; K5 + K10 tank'ı iki kez ödüllüyor mu bakılacak; örnek havuz arketipleri de gerçek veriyle değişecek.
   - ~~9c: K12 split~~ (bitti; 16.8 "K12 karar zinciri"). Ölçüm (10.000 draft): maç başı 0,59 split, %50'si cevaplanıyor, %76'sı kule getiriyor; split yapan takım o objektifi %33 alıyor, maçı %39 kazanıyor (zaten geride olan takım). Genel tablo aynı: Mavi %49,8, süre 29,5, maç başı kule 4,8 → 5,3, scale comp kurtarıyor %34,2 ✓. Dövüşçü Top (split 3) %47,8 → %48,7. Denge aracına split satırları eklendi.
10. ~~Draft karnesi çıktısı (16.11).~~ (bitti; 16.11 "Uygulama")
11. ~~Denge aracına kural etkisi ve kimlik-kimlik raporu → ölçüm.~~ (bitti) Karnedeki kural satırları maç başına (kural, yer) birleştirilir (iki tarafa işlediyse net); rapor: çalıştığı maç, ortalama doğrudan etki, net lehine olan taraf kazanıyor. **Dikkat:** son sütun "kural güçlü" değil "bu kurala sahip draft kazanıyor" demek; kural, draft'ın başka zayıflıklarıyla birlikte gelebilir (K6 kuşatmada lehine olan %41 kazanıyor: poke takımı genel olarak zayıf). Kimlik (`Identity.cs`): her etiket toplamı havuzdaki beklenen takım toplamına bölünür, en yüksek oran ≥ 1,25 ise kimlik o (Engage, Poke, Pick, Koruma = peel + dis, Dive, Split), değilse Karma.
   Ölçüm (10.000 draft, örnek havuz):
   - Kurallar: K5 objektif %96 maç, olay başına 3,7 puan, lehine olan %60 · K6 objektif cezası **%76 maçta** (rakip `en` ≥ 5; havuzda ortalama takım `en` toplamı ~5,75: eşik ortalamanın altında) · K7 gank 5,7 puan ama lehine olan %50 (gürültüde kayboluyor) · K8 nadir (%8) ama lehine olan %73-80 · K10 5,6-5,9 puan, lehine olan %66-73 · koridor kuralları maç başı 50-130 altın (K4 en büyük).
   - Kimlikler: Engage %61,1 (hedef %55-60'ın hemen üstü), **Poke %40,5**, Pick %53,9, Koruma %52,9, Dive %48,4, Split %46,3, Karma %52. Engage vs Poke %66,5, Engage vs Dive %64, Engage vs Split %62; Koruma vs Split %56.
   - Faz D'ye: (1) K6 objektif cezasının eşiği havuz ortalamasına göre (ör. beklenen `en` × 1,4 ≈ 8) ya da kaldırılmalı; Poke kimliğinin tek kazancı kuşatma, objektifte hep ceza yiyor. (2) Engage biraz güçlü: K5 + K10 tank'ı iki kez ödüllüyor (9b'deki not). (3) K7'nin etkisi büyük ama sonuca yansımıyor: pick'in değeri belki yakalanma/gank sıklığında olmalı. (4) Örnek havuz arketip; ayar gerçek 40 şampiyonla yapılacak, şimdi değil.

**Faz C — Veri**
12. ~~40 şampiyon etiketleme~~ (bitti: `data/champions.json`, eskiden `tools/LolDraft.Balance/` altında; taslağı Claude çıkardı, kullanıcı onayladı. Her koridordan 8, her koridorda farklı tipler; 6 hiper taşıyıcı: Kayle, Karthus, Kassadin, Viktor, Jinx, Vayne. Bilinçli seçimler: Ashe'nin oku `en` değil `pick` 3 (engage tank/destek işi, adc'ye `en` K5'i bozar); Gnar ve Jayce koridorda ranged. K13 kombo tablosu yeni listeye göre: Kayle/Jinx/Vayne + Lulu, Leona + Draven, Yasuo + Malphite/Alistar, Orianna + Amumu.) + ~~tutarlılık kontrol aracı~~ (bitti: `dotnet run --project tools/LolDraft.Balance -- --check [--champions havuz.json]`, `PoolCheck.cs`). Yazdıkları: rol başına sayı (öneri ≥ 6), sınıf dağılımı, etiket ortalamaları, hiper taşıyıcılar ve uyarılar: hiper taşıyıcıya benzeyip econ < 3 · econ 3 ama geç < 8 · tank ama fl < 2 ya da econ ≥ 2 · enchanter ama peel + dis < 2 · suikastçı ama mob < 2 (K3 çalışmaz) · melee nişancı (§16.2 koridor menzili) · split ≥ 2 ama top/mid değil (K12) · adc ama en ≥ 2 · güç toplamı 14-22 dışı · hiç etiket yok. Uyarı hata değildir (Kayle bilinçli istisna). Örnek havuzda: tek uyarı Kayle; dis ortalaması 0,35, peel 0,55 (koruma kıt: Poke/Engage sonuçlarını etkiliyor olabilir, 40'lık listede dengeli olsun).

**Faz D — Dengeleme**
13. Veri hattından gerçek altın eğrisi ("X. dk Y altın önde → kazanma oranı"), altın duyarlılığı ve kural ağırlıkları 16.12 hedeflerine oturtulur.
   - **Ayar turu 1** (40'lık havuz, 10.000 draft; her düğme tek tek ölçüldü):

     | # | Değişiklik | Neden | Sonuç |
     |---|---|---|---|
     | 1 | K6 sert engage eşiği 5 → 8 | havuzda ortalama takım `en` toplamı 5: ortalama rakip de "sert engage" sayılıyordu (ceza maçların %61'inde) | ceza %19'a indi ama Poke %42,4 → %43,6: asıl sebep bu değil |
     | 2 | K6 objektifte simetrik: sert engage yoksa poke farkı × 0,5 (±2) | poke'un tek kazancı kuşatmaydı; gerçekte poke objektifi kurar, ona sert engage karşı koyar | Poke %45,6 |
     | 3 | K5'te `dis + peel` engage'i tam ağırlıkla siler (eskiden yarısı) | Engage herkesi yeniyordu, Koruma'yı bile (%57,5); taş-kağıt-makas çalışmıyordu | Engage %59,3 → %56,6, Engage vs Koruma %50, Poke %47, kural farkı 8-9 %65-68 |
     | 4 | ~~K8 koruma şartı sadece `peel` < 2~~ (geri alındı) | Dive %44: K8 maçların %6'sında | K8 %18'e çıktı ama Dive yerinde (%44,5), kural farkı 9 %72'ye çıktı: Dive'ın zayıflığı K10'dan (suikastçıların `fl`'si 0) |
     | 5 | Kuşatma 16. dk'da açılır, eşik dakikayla iner (16. dk 7.000 → 20. dk 4.000) | maçların %12'si tam 20. dk'da bitiyordu (birikme) | 20. dk %3,3; 17-20 arası yayıldı; 24. dk (Baron sonrası) %15 kaldı, gerçekçi |

     Sonuç (önce → sonra): Engage %58,3 → %56,4 (hedef %55-60 ✓) · Poke %42,4 → %47,2 · Pick %52,3 · Koruma %51,2 · Split %47,6 · Dive %44,1 · Karma %50,6 · kural farkı 9-10 %70 ✓, 11+ %76-83 (maçların ~%2,5'i) · 15. dk 5.000+ önde %82 (≤ %85 ✓) · scale comp kurtarıyor %31 ✓ · erken comp %50,5 kazanıyor, %34,6'sını 35'ten önce bitiriyor ✓ · Mavi %49,4 · süre 29,1 dk. Şampiyonlar %41,5 (Brand) - %55,4 (Thresh, Alistar).
     Açık: Dive %44 (suikastçılara `fl` mı, K10'a dive istisnası mı?), poke destekler (Brand %41,5, Karma), kural farkı 11+ (toplam kural d'sine tavan adayı).
   - **Ayar turu 2: 15. dk 5.000+ önde olanın kazanma oranı ~%75'e** (kullanıcı isteği; §1 eğlence önce). Kavram: önde olan bu farkı ya altının güce dönüşmesiyle (`s`) ya da kuşatmayla maça çevirir; geri dönüş kapıları (ödül, yakalanma, throw) onu yavaşlatır. Hesap: 5.000 takım farkı rol başına ~1.000, r ≈ 1,1, güç ×1,15 / ×0,85 → her takım savaşında d ≈ +10 (~%66); 4-6 savaşta öndeki üst üste kazanır.

     | Deneme | 15. dk 5.000+ | 15. dk 3-5k | Ezilen scale comp kurtarıyor | Erken comp kazanıyor / 35'ten önce |
     |---|---|---|---|---|
     | Başlangıç (tur 1 sonu) | %82,1 | %69,1 | %31,1 | %50,5 / %34,6 |
     | Clamp 0,6-1,3 (eskiden 0,5-1,4) | %82,1 | %69,0 | %31,2 | — (geri alındı: 5.000 farkta r ≈ 1,1, clamp'e hiç değmiyor) |
     | **A.** Kuşatmada savunma avantajı (saldıran d −3) | %80,9 | %68,1 | %32,5 | %49,7 / %33,1 |
     | `s` %20 düşük (A'sız yakalanmasız denendi, A üstüne) | %78,0 | %65,7 | %37,9 | %46,0 / %29,6 (geri alındı: C'den kötü) |
     | **B.** A + yakalanma 1.000 başına %2, tavan %20 | %79,1 | %66,0 | %35,6 | %48,1 / %30,9 |
     | **C. (seçildi)** B + `s` %10 düşük | **%76,7** | %65,2 | %37,8 | %46,6 / %29,8 |

     **Yapısal gerilim:** 15. dk'da büyük farkla önde olan çoğunlukla erken comp; önde olanı yavaşlatan her mekanik geride kalan scale comp'a yarar. Bu yüzden "ezilen scale comp kurtarıyor" hedefi %25-40'a genişletildi (geride kalanın şansı = eğlence). C'de diğerleri: Mavi %49,8, süre 29,8 dk, ruhu alan %65,9, yakalanma maç başı 1,06, Engage %57,0, Poke %46,2, Dive %44,0.
     Açık (tur 3): erken comp %46,6'ya düştü (35'ten önce %29,8, hedefin hemen altı) → küçük telafi adayı: 16-19. dk kuşatma eşiği biraz düşük ya da erken güç eğrisi.
   - **Ayar turu 3 (denendi, geri alındı):** erken kuşatma eşiği dakikada −750 yerine −500 (16. dk 6.000). Etkisiz: erken comp %46,5, 35'ten önce %29,9 (gürültü içinde). Eşik bağlayıcı değil; erken comp 16-19. dk'da kuşatma şartını (bir koridorda iki kule) nadiren sağlıyor. Erken comp'un %46,5'i tur 2'nin (C) bilinen bedeli olarak kalıyor; telafi motor yerine veride aranabilir (erken şampiyonların `e`/`m` değerleri) ya da kule şartında. Şimdilik açık, öncelik düşük.
   - ~~Gerçek eğri~~ (bitti: `data-pipeline/05_economy.py` → `out/economy.json`; denge aracıyla aynı ölçümler). Not: `DRAGON_SOUL_GIVEN` ruhun alındığı an değil (2. ejderden sonra ruh türü, `teamId` 0); ruh = 4. ejderi ilk kesen takım.

     | Ölçüm | Gerçek (EUW Challenger/GM solo, 495 maç) | Motor (10.000 draft, adım 11) | Hedef |
     |---|---|---|---|
     | Ortalama süre | 26,4 dk | 29,5 dk | 25-32 |
     | Maç başı kill | 54,6 | 22,8 | 15-30 |
     | 14. dk CS (koridorcu + ormancı) | 111 | 102 | — |
     | 15. dk ortalama takım altın farkı | 3.567 | 3.128 | — |
     | 15. dk önde: 0-1.499 / 1.500-2.999 | %57 / %64 | %53 / %60 | — |
     | 15. dk önde: 3.000-4.999 / 5.000+ | **%84,5 / %98,5** | %68 / %79 | %70-80 |
     | 10. dk önde 1.500-2.999 | %79 | %61 | — |
     | Ruhu alan kazanıyor | %96 (100 maç) | %69 | %65-75 |
     | 14. dk 3.000+ geride kurtarıyor | %8,5 (223 maç) | %34 (sadece scale comp) | %25-35 |

     Okuma: solo kuyrukta kartopu motordan çok daha sert (3.000+ önde %85-98, geride olan %8,5 kurtarıyor). Ama solo kuyruk **teslimle** biter (geride olan 15-20. dk'da bırakır; ortalama 26,4 dk) ve koordinasyon zayıftır; turnuva oyunu daha az kill ve daha çok geri dönüş üretir.
     **Karar (kullanıcı): eğlence önce (§1).** Motor solo kuyruğa oturtulmaz; "turnuva hissi" hedefleri kalır, geride olanın her zaman gerçek şansı olur. Gerçek veri sadece yön verir: önde olanın kazanma oranı en fazla %80-85 (5.000+ önde için üst sınır), erken fark biraz daha belirleyici olabilir (gerçekte 10. dk 1.500+ önde %79). Geri dönüş hedefi %25-35 kalır. Kill sayısı turnuvaya yakın (15-30).
   - **Ayar turu 4** (40'lık havuz, 10.000 draft, seed 1; başlangıç tur 2 C):

     | # | Değişiklik | Neden | Sonuç |
     |---|---|---|---|
     | 1 | K8 iki yönlü: etkin dive = `dive` − rakip `peel`, fark × 0,5 (±3); hiper taşıyıcı ve `fl` şartı kalktı | Dive %44: K8 maçların ~%6'sında çalışıyordu; tank dive'ı durdurmaz, peel durdurur | Dive %44,0 → %49,5 ✓ · Engage %57,0 → %58,2 · Poke %46,2 → %44,6 · K8 objektif savaşı olan maçların %84'ünde (ort. 1,8 puan, lehine olan %55) · scale comp kurtarıyor %36,9 · Mavi %49,8, süre 29,7 |

     Karar (kullanıcı): K8 kalıyor; "her maçta küçük etki" (küçük farklara eşik) sonraki değişikliklere göre yeniden bakılacak.

     **Poke teşhisi** (hepsi denendi, geri alındı; başlangıç: Poke %44,6, Brand %40,7, Engage vs Poke %66,8):

     | Deney | Poke | Brand | Engage vs Poke |
     |---|---|---|---|
     | E1: K6 objektifte "poke kurdu" 0,5 → 1,0, tavan 2 → 3 | %46,0 | %41,3 | %65,8 |
     | E2: Brand `pick` 1 → 2 (veri) | %44,9 | %40,7 | %65,1 |
     | E3: E1 + E2 | %46,3 | %41,5 | %64,5 |
     | E4: K6 objektif kuralı son savaşta da | %45,1 | %41,0 | %67,7 |
     | E5: Brand `m` 7 → 8 (güç) | %44,9 | %41,6 | %66,2 |

     Okuma: ne K6'nın ağırlığı ne Brand'in gücü düğme. Brand'in sorunu getirdiği değil **getirmediği**: etiket toplamı 4 (poke 3, pick 1); destek koltuğundaki diğerleri 7-13 (Leona/Alistar `fl 3 en 3`, Lulu/Janna `dis/peel 3`). Brand'li takım K10'a (frontline), K5'e (engage) ve K8'den beri rakibin dive'ına açık. Kuşatmada poke'u fazla olan +4,3 puan alıp yine %46,9 kazanıyor: poke draft'ı objektifleri kaybedip savunmaya düşüyor. Kural ayarının tavanı ~%46.

     | # | Değişiklik | Neden | Sonuç |
     |---|---|---|---|
     | 2 | **K6 poke itişi** (kullanıcı kararı): dk ≥ 14, koridor anında normal fırsat yoksa poke'u fazla olan takım kuleyi savunan koridordayken de alır, %1 × poke farkı (≤ %5). Kule = fırsat kuralının tek istisnası (`MatchRun.Towers.cs` `TryPokePush`) | Poke'un gerçek gücü kule kırmak; frontline'sız kazanma yolu kule → kuşatma (orada K6 +4) | Poke %44,6 → **%48,4** · Engage vs Poke %66,8 → %61,4 (karşı hâlâ çalışıyor) · Poke vs diğerleri %47,5-52 · maç başı kule 5,3 → 6,6 · erken comp %46,3 → %47,1, 35'ten önce %29,5 → %32,2 ✓ · scale comp kurtarıyor %35,5 · Engage %57,3 · Dive %47,1 · Mavi %50,3 · süre 29,2. Şampiyonlar: Caitlyn %51,9, Karma %51,1, Ezreal %50,9, Jayce %46,9, Karthus %47,3, **Brand %41,8** |
     | 2b | ~~%1,5 × fark, ≤ %7~~ (geri alındı) | daha güçlüsü | Poke %49,0, kule 6,9: doyuyor, değmez |

     Açık: Brand %41,8 kural değil koltuk sorunu (destekte boş etiket); veride çözülecek (ayrı karar). Dive %49,5 → %47,1 (gürültü sınırında, izlenecek).

     **Kural toplamına tavan** (adım 3): takım savaşında iki tarafın kural etkilerinin net toplamı ±T (`TeamRules.CappedTotal`; çatışmada sadece K7 ±3, tavan değmez). Karnedeki kural etkisi "bu kural olmasa" ihtimaline tavanla bakar (tavana takılmış savaşta fazlalık kural ~0). Rapordaki "kural farkı" ekseni tavansız ham draft farkı (son savaş, dk 35).

     | Kural farkı | Tavansız | T = 10 | **T = 8 (seçildi)** | T = 6 |
     |---|---|---|---|---|
     | 4 | %57,5 | %57,5 | %57,5 | %57,2 |
     | 5-6 | %60,3 / %61,6 | %60,3 / %61,5 | %60,4 / %61,4 | %59,6 / %60,8 |
     | 7-8 | %64,4 / %65,1 | %64,0 / %64,7 | %63,3 / %63,6 | %61,5 / %61,0 |
     | 9-10 | %67,4 / %70,0 | %67,4 / %68,6 | %65,6 / %66,4 | %59,8 / %61,2 |
     | 12 / 14 | %79,1 / %78,8 | %75,0 / %76,9 | %71,5 / %73,1 | %66,3 / %67,3 |
     | Engage / Poke | %57,3 / %48,4 | %57,0 / %48,5 | %56,5 / %48,8 | %55,5 / %49,1 |
     | Brand | %41,8 | %42,1 | %42,6 | %43,6 |

     T = 8: eğri tekdüze kalıyor, fark 12+ ~%71-73 (önce %79-82; 12+ maçların ~%3'ü, hata payı ±6). T = 6 eğriyi 6'dan sonra %61'de düzleştiriyor: "çok daha iyi draft" ödüllenmiyor. Tavansız (T = 99) önceki ölçümü birebir verdi: tavan başka hiçbir şeyi değiştirmiyor. Diğerleri değişmedi: Mavi %50,4, süre 29,2, erken comp %47,1 / %32,2, scale comp kurtarıyor %35,6, Engage vs Poke %60,4.

     **Rol dışı kumarın kaldıracı** (adım 4; `--off-role 0.1`, hepsi denendi, geri alındı). Sütunlar: rol dışı oyuncunun takımı kazanıyor · maç sonu rol rakibinin 1.000+ önünde ("tuttu") · 1.000+ gerisinde. Kendi rolünde: %50,9 · %29,9 · %27,6.

     | Deney | Kazanma | Tuttu | Tutmadı |
     |---|---|---|---|
     | Bugün (ceza %20-35, lane fazı gürültü × 1,5) | %42,2 | %19,3 | %39,4 |
     | Rol dışı koridorda sürpriz ihtimali × 2 / × 3 / × 4 (yazı-tura kill) | %42,2-42,3 | %19,4-19,6 | %39 |
     | "Rolü kaptı": 14. dk rol rakibinden öndeyse ceza kalkar | %44,5 | %22,6 | %37,0 |
     | Aynısı, ceza yarıya iner / eşik 500 altın | %43,1 / %43,3 | %21,0 / %20,9 | %38 |
     | Ceza tablosu × 0,75 (%15-26) | %43,9 | %21,1 | %36,7 |
     | Ceza tablosu × 0,5 (%10-18) | %46,0 | %23,0 | %34,0 |

     Okuma: sürpriz lane fazında rol dışı koridorda ~0,2 olay (× 4 ile ~1); tek kill maç boyu süren cezayı oynatmıyor. "Rolü kapma" da az tetikleniyor (cezayla 14. dk'da önde olmak nadir). Cezayı yarıya indirmek bile "tuttu"yu %23'e taşıyor: **kumar yapısal olarak ~beşte bir tutuyor; oynaklık düğmesi yok, tek gerçek düğme bedel (kazanma oranı)**.

     Karar (kullanıcı): bedel sertleşsin ("support top oynayan takım %40 kazanmamalı"). Ceza dilimine göre takım kazanıyor:

     | Tablo (yakın / orman / geçiş / uzak) | Yakın | Orman | Geçiş | Uzak | Ortalama · tuttu |
     |---|---|---|---|---|---|
     | Eski %20 / %25 / %30 / %35 | %45,7 | %42,8 | %42,0 | %40,5 | %42,2 · %19,3 |
     | %25 / %30 / %40 / %45 | %44,1 | %41,0 | %39,7 | %39,4 | %40,7 · %17,3 |
     | %22 / %30 / %40 / %50 | %45,0 | %41,3 | %39,9 | %37,4 | %40,1 · %17,4 |
     | **%22 / %30 / %45 / %60 (seçildi)** | %45,4 | %42,3 | %39,0 | **%35,6** | %39,5 · %16,6 |
     | %25 / %35 / %50 / %65 | %44,3 | %42,1 | %38,6 | %34,9 | %38,8 · %15,9 |

     Ceza büyüdükçe etkisi azalıyor (bir oyuncu takım gücünün beşte biri, altın çarpanı tabanı 0,5): uzak rol %35 → %60 sadece 5 puan. Seçilen tablo yakın rolü neredeyse aynı bırakıyor (makul esneklik: Syndra top), uzak rolü belirgin cezalandırıyor (Leona top). Rol dışısız ölçümler değişmez (ceza sadece rol dışında).

     **Brand** (adım 5, veri; geçici havuz dosyasıyla ölçüldü): poke 3, pick 1 → %42,6 · + pick 2, peel 1 → %46,2 · + pick 2, peel 2 → %50,0 · + pick 2, dis 1, peel 1 → %47,8. Peel işe yarıyor (K5 engage'ini, K8 dive'ını siler) ama Brand peel şampiyonu değil. Brand'in asıl değeri takım savaşında AoE hasar (yanma, seken ulti); etiket setinde karşılığı yok, sadece e/m/l'de (`m` 7 → 8 etkisiz, E5). Karar (kullanıcı): sadece gerçekçi olan **pick 2** (yanan hedefe stun) → Brand %43,2 (gürültü sınırında); asıl çözüm ileride `aoe` etiketi (takım savaşı hasarı / toplu CC: Brand, Orianna, Karthus, Malphite, Amumu, Yasuo...; şimdi K13 kombo tablosu kısmen karşılıyor). Diğerleri: Poke %49,2, Engage %56,7, Dive %46,6, Mavi %50,4.

     **Tur 4 sonu.** Dive %46,6 kabul (kullanıcı): kimlikler %46-52 bandında (Split %47, Pick %49, Poke %49), taş-kağıt-makas çalışıyor (Koruma > Dive %55, Dive > Split %53). Gerçek "başarılı dive oranı" ölçülemiyor (Riot verisi comp ya da dive olayı işaretlemiyor; solo kuyruk referans değil) ve gerçekte çok değişkene bağlı (kaç kişi dalıyor, tank hasarı emiyor mu). K8 bilerek basit: dalış toplamı − rakip peel; tankın hasarı emmesi K8'de yok, frontline K10'da. Açık kalan: Brand (→ `aoe` etiketi).
   - **Ayar turu 5: `aoe` etiketi ve K14 toplu hasar** (EKONOMI-V2 §16.2, §16.8). Tanım kullanıcıyla: hasar, CC değil (toplu CC `en`'de; yoksa engage tank'lar iki kez ödüllenir). Tank'lar hasar yapmaz (kullanıcı): Malphite 0, Amumu 1. 18 şampiyon: aoe 3 Brand, Karthus · 2 Orianna, Viktor, Jinx, Kayle · 1 Darius, Gnar, Amumu, Sejuani, Graves, Syndra, Yasuo, Jayce, Varus, Ezreal, Ashe, Karma. Havuz ortalaması 0,65.

     | Ayar | Brand | Dive | Erken comp | Orianna | Poke |
     |---|---|---|---|---|---|
     | K14 yok (`0bec59f`) | %43,2 | %46,6 | %47,1 | ~%55,5 | %49,2 |
     | 0,5 × fark (±3), Orianna 3 | %46,3 | %42,4 | %44,6 | %59,9 | %51,7 |
     | aynısı, wombo × 1,0 (yok) | %46,5 | %43,1 | %44,3 | %59,3 | %51,7 |
     | 0,75 × fark (±3), Orianna 3 | %47,3 | %41,1 | %43,9 | %60,9 | %52,2 |
     | 0,5 × fark (±3), Orianna 2 | %46,4 | %42,6 | %44,6 | %58,5 | %51,7 |
     | 0,35 × fark (±2), Orianna 2 | %45,2 | %43,6 | %44,9 | %58,0 | %51,0 |
     | **0,25 × fark (±2), Orianna 2 (seçildi)** | **%44,8** | %44,4 | %45,2 | %57,7 | %50,5 |

     Okuma: K14 takım savaşı değerini toplu hasarcılara verir; onlar çoğunlukla geç oyun büyücü/nişancıları (Orianna, Viktor, Jinx, Karthus, Kayle). Kaybeden: aoe'si doğru olarak 0 olan Dive (suikastçılar tek hedef) ve erken comp. Brand'e kazandırılan her puan Dive/erken comp'tan ~bir puan götürüyor; ağırlık takası yumuşatıyor, kaldırmıyor. Wombo çarpanı ölçümde neredeyse etkisiz ama kavram olarak kaldı (Brand'i engage'li takımda değerli kılar, karnede "Wombo" metni). Karar (kullanıcı): yumuşak ayar. Diğerleri: Mavi %50,4, süre 29,3, Engage %56,9, Koruma %52,1, scale comp kurtarıyor %36,7, erken comp 35'ten önce %31,0 ✓, kural farkı 10 %67, 12 %65.
     Açık: Orianna %57,7 (aoe değil: her etiketten biraz alıyor, en 2 · peel 2 · poke 2 + K13 kombo; veri meselesi). Dive %44,4 ve erken comp %45,2 bandın alt sınırında.

**Faz H — Havuz genişletme (40 → 80)**
- H1: `data-pipeline/06_champions.py` (Data Dragon 173 şampiyon + 500 maçtan rol dağılımı → `out/champion_candidates.json`). H2: 40 yeni şampiyon, rol başına 8, taslak Claude, onay kullanıcı (Aatrox ve Rengar geç gücü 5 → 6). Havuz kontrolü temiz; dis 0,45 → 0,36, peel 0,60 → 0,49 (koruma biraz daha kıt).
- **H3 denge, ilk ölçüm (80'lik havuz, 10.000 draft):** Mavi %50,0, süre 29,3, kill 24,6. Kimlikler: Engage %57,9 · Poke %48,7 · **Pick %44,8** (40'lıkta %48) · Koruma %54,8 · Dive %49,0 · Split %46,6. Erken comp %44,3, 35'ten önce %27,8 (hedef 30'un altı). Kural farkı 10 %70,6, 12 %74,4. Şampiyon başına ~2.500 maç, hata payı ±2. Dışarıda: Orianna %58,6 · Pyke %37,9 · Blitzcrank %41,4; sınırda Garen %43,1, Draven %43,4, TF %43,9, Elise %44,1 (hepsi pick ya da erken baskı).
- **Teşhis:** pick'in değeri (K7 çatışma, gank, yakalanma) objektife taşınmıyordu; K7 çatışmada lehine olan %46,8 kazanıyordu. İki engel: (1) takım savaşında ölüler de sayılıyordu (güç ve etiket), (2) yakalanma objektiften ≥ 50 sn önce, respawn 20-45 sn: yakalanan savaşa yetişiyordu.

  | Adım | Pick | Engage vs Pick / Pick vs Koruma | Erken comp / 35'ten önce | Kural farkı 10 / 12 | Pyke / Blitzcrank |
  |---|---|---|---|---|---|
  | İlk ölçüm | %44,8 | %64,8 / %39,5 | %44,3 / %27,8 | %70,6 / %74,4 | %37,9 / %41,4 |
  | (1) savaşa sadece yaşayanlar girer (kullanıcı: "kesinlikle düzeltilmeli") | %45,5 | — / %40,6 | %45,0 / %29,3 | — | %39,3 / — |
  | **(1) + (2) objektif öncesi yakalama** (8-25 sn önce rastgele, %4 × pick farkı ≤ %25; §16.9) | **%50,0** | %54,0 / %46,2 | **%48,0 / %32,9** ✓ | %64,8 / %65,1 | %41,5 / %43,0 |

  Sonrası diğerleri: Mavi %49,9, süre 29,2, kill 25,1, Engage %56,0, Koruma %52,7, Poke %49,1, Dive %49,0, scale comp kurtarıyor %33,3 ✓, K7 çatışmada lehine olan %50,6 (artık nötr). Şampiyonlar: üstte Thresh %58,8 (pick 3 + fl/en), Orianna %56,8, Galio %55,4; altta Pyke %41,5, Blitzcrank %43,0, Garen %43,5, Draven %43,6.
- **H3 veri** (20.000 draft, şampiyon başına ±1,4): Thresh fl 2 → 1 ve sınıf enchanter/tank (ranged fener desteği, ön saf tank değil) %59,3 → %57,5 · Blitzcrank en 1 → 2 (kanca savaşı açar) %43,4 → %45,6 · Garen geç 5 → 6 %44,3 → %45,0. Denendi, etkisiz: Pyke en 2 + mob 3 (%41,3 → %41,9), Draven orta 6 → 7 (%43,3 → %43,7). Karar (kullanıcı): Pyke (~%41) ve Draven (~%43) olduğu gibi: ikisi de kartopu yapamazsa düşen şampiyon (Pyke destek koltuğunda fl/peel 0 ve geç 4; Draven 9-6-5, takım etiketi yok), gerçek karakterleri bu. Son ölçüm: Mavi %49,7, süre 29,2, kill 25,1, Engage %55,2, Poke %49,0, Pick %50,5, Koruma %53,3, Dive %49,0, Split %45,7, erken comp %48,5 / %32,5 ✓, scale comp kurtarıyor %32,1 ✓, kural farkı 10 %65,4, 12 %68,7. H3 bitti.
- **H4 K13 kombo tablosu 7 → 15** (20.000 draft, aynı seed, önce/sonra): Xayah + Rakan, Yasuo + Yone, Yasuo + Wukong, Miss Fortune + Amumu, Kai'Sa + Nautilus, Lucian + Braum, Pyke + Draven, Kalista + Blitzcrank (taslak Claude, onay kullanıcı). Bilinçli dışarıda: Thresh (%57,5) ve Orianna (~%56) yeni kombo almadı; Yasuo'ya daha fazla knock-up ortağı (Jarvan, Rell, Rakan, Sejuani) eklenmedi, 4'te kaldı. "Bir şampiyon tek komboya girer" kuralı yok, ±8 tavan yeterli sayıldı. Sonuç: K13 objektiflerde %5,3 → %11,2 maçta, kombolu taraf %57,4 → %54,7 kazanıyor (kombo sıklaşınca tek başına ağırlığı düştü). Üyeler gürültü içinde kıpırdadı (+0,1…+0,5): Yasuo %51,1 → %51,6, Nautilus %53,6 → %54,0, Pyke %40,6 → %41,1, Draven %43,2 → %43,6. Genel değişmedi: Mavi %49,7, süre 29,2, erken comp %48,7 / %32,6 ✓, scale comp kurtarıyor %32,0 ✓. Rastgele ayna draft'ta ikilinin aynı takıma düşmesi seyrek; asıl etki oyuncu bilerek kombo seçince, o da +2 ile sınırlı.

**Faz H parti 1 — Havuz 80 → 125 (rol başına 9 yeni)**
- Seçim: aday listesinde havuz dışı 93 şampiyon; en çok oynananlar, koridorda tip çeşitliliği ve koruma açığı (H2'den beri `peel`/`dis` kıt → Nami, Soraka, Milio, Taric, Zilean). 500 maçlık örneklemin rol bilgisi gürültülü (Quinn ormanda, Lux nişancıda), roller oyun bilgisiyle. Ertelendi (parti 2): Locke, Zaahen, Yunara (kitleri yeterince bilinmiyor, etiket tahmin olur), Ambessa, Pantheon, Zoe, Hwei, Aurora, Ryze, Rek'Sai…
  - top: Shen, Gangplank, Riven, Sett, Mordekaiser, Dr. Mundo, Vladimir, Tryndamere, Teemo · jg: Ekko, Diana, Nocturne, Kindred, Kayn, Nunu & Willump, Master Yi, Zac, Gragas · mid: Katarina, Fizz, Lissandra, Azir, Veigar, Anivia, Annie, Talon, Aurelion Sol · adc: Zeri, Kog'Maw, Twitch, Samira, Smolder, Ziggs, Corki, Nilah, Swain · sup: Nami, Soraka, Milio, Taric, Morgana, Zilean, Lux, Seraphine, Tahm Kench.
  - Bilinçli: Nilah melee nişancı (`--check` uyarısı, Kayle gibi); Gangplank ve Tryndamere `econ` 3 ama dövüşçü (hiper taşıyıcı sayılmaz). Hiper taşıyıcı 9 → 16 (Vladimir, Azir, Veigar, Aurelion Sol, Zeri, Kog'Maw, Twitch, Smolder).
- Taslak ölçümle düzeltildi (geçici havuz dosyası, 30.000 draft, şampiyon başına ±1,4-1,6): Lissandra `en` 3 → 2 (%56,1 → %53,5; engage'i tek hedefli ulti + pençe, toplu değil) · Vladimir `aoe` 2 → 3 (%44,8 → %45,6; hourglass + flash + ulti savaşı tek başına çevirir) · Twitch `mob` 1 → 2 (`--check`: suikastçı ama mob 1 → K3 hiç çalışmaz; görünmezlik + hız). Kullanıcı: Smolder 3-7-10 → 4-7-9, Aurelion Sol ve Kog'Maw geç 10 → 9. K13 +2 ikili: Lucian + Nami, Kog'Maw + Lulu (önerilen Samira + Rell ve Master Yi + Taric kullanıcı kararıyla çıkarıldı).
- **Son ölçüm (125'lik havuz, 30.000 draft):** Mavi %50,0, süre 29,2, kill 25,0. Kimlikler: Engage %54,3 · Poke %49,5 · Pick %49,8 · Koruma %51,7 · Dive %49,7 · Split %47,0 (80'liğe göre daha sıkı: Engage %55,2, Koruma %53,3 idi). Erken comp %49,5 / 35'ten önce %33,3 ✓, scale comp kurtarıyor %33,4 ✓, kural farkı 10 %63,2, 12 %67,6. Yeni 45'in hepsi taslak ölçümünde bantta; son ölçümde kenarda Lissandra %55,1 ve Teemo %44,8 (taslakta %53,5 / %46,9: havuz değişince gürültü içinde oynadılar). Eskiler: Orianna %56,8, Alistar %54,7, Thresh %54,6, Ornn %53,8, Karthus %44,9, Blitzcrank %44,5, Draven %42,7, Pyke %40,9. Taslakta Alistar %57 / Ornn %55,5 görünmüştü (yeni gelenlerin çoğu `fl` 0 → `fl` 3 + `en` 3 tank değerlendi); son ölçümde kenara döndüler. İzleme: Orianna, Lissandra, Teemo; kalan ~45 şampiyondan sonra yeniden.

**Faz H parti 2 — Havuz 125 → 170 (kalan hepsi)**
- Seçim: havuz dışındaki 48 adaydan Locke, Zaahen ve Yunara çıkarıldı (kullanıcı kararı: kitleri bilinmeden etiket tahmin olur), kalan 45'in hepsi. Ana roller: top 14, jg 12, mid 10, sup 9, adc 0 (gerçek oyundaki saf nişancılar Yunara hariç zaten havuzda; Quinn ve Mel'in ikinci rolü adc). Havuzda Bot'ta oynayabilen 27, diğer koridorlarda 38-51; fearless bo5'in son maçında 19 adc açık kalır.
  - top: Ambessa, Olaf, Gwen, Yorick, Nasus, Singed, Volibear, Kled, Urgot, Illaoi, Quinn, Cho'Gath, Trundle, Heimerdinger · jg: Shaco, Rek'Sai, Ivern, Skarner, Shyvana, Briar, Udyr, Evelynn, Rammus, Bel'Veth, Fiddlesticks, Warwick · mid: Zoe, Aurora, Ryze, Hwei, Naafiri, Akshan, Vex, Malzahar, Qiyana, Mel · sup: Sona, Yuumi, Maokai, Zyra, Vel'Koz, Xerath, Neeko, Pantheon, Poppy.
- Taslak ölçümle düzeltildi (geçici havuz; 30.000 draft ±2,0, sonra 60.000 draft ±1,2): Ambessa orta 8 → 7 (%56,1 → %52,0; güç toplamı 22, etiketleri geniş) · Hwei `aoe` 2 → 1 (%55,9 → %53,9; ulti toplu hasar ama Brand seviyesinde değil) · Yorick `pick` 1 → 2 (%43,7 → %45,5; W kafesi) · Bel'Veth `split` 2 → 1 (`--check`: sadece orman, K12 top/mid'de). Kullanıcı: Olaf geç 5 → 6, Nasus erken 3 → 4, Warwick geç 5 → 6, Pantheon erken 9 → 8. K13 +1: Yuumi + Zeri → 18.
- 170'lik havuzda şampiyon başına maç azaldı: 30.000 draft'ta hata payı ±2,0; artık ölçüm **60.000 draft** (±1,0-1,4).
- **Son ölçüm (170'lik havuz, 60.000 draft):** Mavi %50,1, süre 29,3, kill 25,0. Kimlikler: Engage %54,0 · Poke %50,4 · Pick %49,4 · Koruma %50,9 · Dive %49,6 · Split %47,2 (şimdiye kadarki en sıkı). Erken comp %49,7 / 35'ten önce %32,4 ✓, scale comp kurtarıyor %32,7 ✓, kural farkı 10 %64,3, 12 %67,7. K13 objektiflerde %2,9 maçta (havuz büyüdükçe ikililer seyrekleşiyor). Kullanıcı değişiklikleri: Warwick %50,8, Olaf %50,1, Nasus %48,8, Pantheon %47,3. Bant dışı: Thresh %56,4, Orianna %56,3, Ornn %55,8 · Fiddlesticks %44,9, Vladimir %44,7, **Bel'Veth %43,5** (taslakta %44,9), Draven %42,9, Pyke %41,3 (son ikisi bilinçli). Sonraki denge turu adayları: Thresh/Orianna/Ornn ve Bel'Veth/Vladimir/Fiddlesticks.

**Faz H denge turu (170'lik havuz, 60.000 draft, ±1,0-1,4)**
- Yöntem: bant dışındaki her şampiyona oyun bilgisine dayanan tek değişiklik, hepsi birlikte geçici havuzda ölçüldü (`--champions`); kullanıcı onayından sonra `champions.json`'a yazıldı. Gerçek havuzdaki ölçüm geçici havuzdakiyle bayt bayt aynı (seed'li motor).

  | Şampiyon | Değişiklik | Önce → sonra | Neden |
  |---|---|---|---|
  | Thresh | `en` 2 → 1 | %56,4 → %54,0 | kancası `pick` 3'te; takımı açan engage'i yok |
  | Orianna | `pick` 1 → 0 | %56,3 → %53,9 | her etiketten biraz almıştı; tek kişiyi yakalayan aracı yok |
  | Ornn | `dive` 1 → 0 | %55,8 → %54,4 | ön saf tank, arka hatta atlamaz |
  | Fiddlesticks | `aoe` 2 → 3 | %44,9 → %46,4 | flash + ulti savaşı tek başına çevirir (Karthus/Brand sınıfı) |
  | Vladimir | erken 3 → 4 | %44,7 → %46,0 | etiket (`aoe` 3) yetmedi; lane'de 3 fazla zayıftı |
  | Bel'Veth | orta 7 → 8, `aoe` 1 → 2 | %43,5 → %45,7 | objektif kontrolü (void) modelde yok; sadece orta güç %44,8'de bıraktı, E + ulti formu toplu hasar |

- Sonrası: Mavi %50,0, süre 29,3, Engage %53,8 · Poke %50,5 · Pick %49,3 · Koruma %50,8 · Dive %49,4 · Split %47,3, erken comp %49,5 / 35'ten önce %32,2 ✓, scale comp kurtarıyor %32,6 ✓, kural farkı 10 %64,6, 12 %67,0. Kenarda, hata payından az: Alistar %55,1, Lucian %44,9 (önceki ölçümde %53,9 / ~%45; gürültü, dokunulmadı). Bilinçli: Draven %43,0, Pyke %41,6. Bandın dışında başka şampiyon yok.

**Gank zamanı + ormancı istilası (2026-11-24, 170'lik havuz, 60.000 draft, §8.34)**
- Motor değişikliği: gank pencerelerde rastgele saniyede (sabit 40. sn değil), maçların %20'sinde 4:05-4:40 istilası. Zar sırası değiştiği için aynı ölçüm eski motorla da koşturulup şampiyon şampiyon karşılaştırıldı (aynı draft seed'i).
- Genel: Mavi %50,0 → %49,8, süre 29,3 → 29,6, kill 25,1 → 25,5. Kimlikler: Engage %53,8 → %53,3 · Poke %50,5 · Pick %49,3 → %49,8 · Koruma %50,8 → %51,0 · Dive %49,4 → %49,5 · Split %47,3. Erken comp %49,5 → %49,6 / 35'ten önce %31,3 ✓, scale comp kurtarıyor %32,6 → %33,7 ✓.
- Rol başına ortalama değişim ≈ 0 (ormancı −0,02, top +0,09, mid −0,06, adc −0,03, sup +0,02); saçılma her rolde ±0,7-0,8, hata payı kadar. Aynı profilde ters yönler (Elise erken 9: −1,2; Lee Sin erken 9: +1,5): gürültü, sistematik etki yok.
- Kenarda, hata payından az (dokunulmadı): Elise %45,9 → %44,7, Master Yi %45,4 → %44,6, Hwei %54,9 → %55,1, Alistar %55,1 → %55,5; Lucian %44,9 → %45,7 banda döndü. Bilinçli: Draven %41,6, Pyke %41,3.

**Zar akışları (2026-11-27, 170'lik havuz, 60.000 draft, §8.47)**
- Motor değişikliği: alt sistem başına zar akışı (DESIGN.md §4.1); davranış aynı, her maç farklı.
- Mavi %50,0, süre 29,6, kill 25,5. Kimlikler: Engage %53,6 · Poke %50,7 · Pick %49,6 · Koruma %50,8 · Dive %49,3 · Split %47,2. Erken comp %48,8 / 35'ten önce %30,1 ✓, scale comp kurtarıyor %34,7 ✓. Önceki temelle farklar hata payı içinde. Kenarda: Alistar %56,1, Lucian %44,8; bilinçli Draven %41,8, Pyke %41,9. Yeni temel bu ölçüm.

**Harita düzeni B (2026-11-27, 170'lik havuz, 60.000 draft, §8.48)**
- Motor değişikliği: düzen (Koridorlar / Grup / 1-4 / 1-3-1) kule fırsatını, koridor kill'lerini, gank hedefini ve kuşatmanın koridorunu belirler; ekonomi rol çiftleri olarak aynı.
- Mavi %49,8, süre 28,4, kill 24,2, kule 6,4 → 11,4, kuşatmayla biten %49,0 → %57,5 (24. dk %29,4). Kimlikler: Engage %53,9 · Poke %50,7 → %48,6 · Pick %50,6 · Koruma %51,1 · Dive %50,6 · Split %47,8. Erken comp %49,9 / 35'ten önce %35,0 ✓, scale comp kurtarıyor %33,1 ✓. Kenarda: Alistar %55,8; bilinçli Draven %42,1, Pyke %42,4.
- Açık: kule ve kuşatma sıklığı → C adımında ayarlandı (aşağıda).

**Kule baskısı, harita düzeni C (2026-11-27, 170'lik havuz, 60.000 draft, §8.49)**
- Motor değişikliği: boş koridorda kule kesin değil, kişi sayısına göre ihtimal; savunan varken sayı üstünlüğü de kule getirir; iç ve inhibitör daha zor.
- Mavi %49,8, süre 28,9, kill 24,5, kule 7,6 (A'da 6,4, B'de 11,4), kuşatmayla biten %54,3 (A %49,0, B %57,5). Kimlikler: Engage %54,1 · Poke %49,6 · Pick %50,6 · Koruma %51,0 · Dive %50,0 · Split %47,2. Erken comp %50,1 / 35'ten önce %33,7 ✓, scale comp kurtarıyor %33,2 ✓. Kenarda: Alistar %56,2; bilinçli Draven %41,9, Pyke %42,9. Yeni temel bu ölçüm.

**Konumlu yakalanma + arkadan kapatma, harita düzeni D (2026-11-27, 170'lik havuz, 60.000 draft, §8.50)**
- Motor değişikliği: yakalanmanın yeri ve yardımı (gelirse küçük savaş), objektif savaşında çukurun öbür ucundan arkadan kapatma (d +1, ilk kill carry'ye).
- Mavi %50,0, süre 28,2, kill 24,3, kule 7,4, kuşatmayla biten %60,6 (C %54,3), yakalanma 0,86 (C 1,43), 15. dk 5.000+ önde %82,5 (C %79,7; hedef %70-80 ✗). Kimlikler: Engage %54,7 · Poke %49,6 · Pick %50,3 · Koruma %50,7 · Dive %50,0 · Split %46,9. Erken comp %51,1 / 35'ten önce %37,5 ✓, scale comp kurtarıyor %29,9 ✓.
- Açık: kartopu (yukarıda); %25 yardım denemesi (10.000 draft) 5.000+ önde %81,7, yetmedi. Sıradaki ayar adayları: yardım ihtimali, arkadan kapatmanın açılış kill'i, yakalanma ihtimali. → Aşağıda çözüldü.

**D'nin denge turu: yardım geç gelir (2026-11-28, 170'lik havuz, §8.51; kullanıcı dışarıdayken Claude karar verdi)**
- Ayrıştırma (10.000 draft, her parça geçici kapatılarak; 15. dk 5.000+ önde / kuşatmayla biten): D %83,2 / %60,5 · yardım kapalı %80,2 / %55,0 · arkadan kapatma kapalı %82,9 / %59,4 · ikisi de kapalı %80,5 / %53,7. Suçlu yardım: yardım gelince kurban da savaşa giriyor, savaşı genelde önde olan kazanıyor, yakalanma geri dönüş aracı olmaktan çıkıp kartopuna dönüyordu. Arkadan kapatmanın payı gürültü içinde (açılış kill'i kapalı: %79,9, açık %80,2).
- Karar: yardım geç gelir. Kurban yine düşer, sonra avcılarla yardımcılar arasında küçük savaş, kazanan 1 kill (takas ya da avcıların kazancı). Arkadan kapatma aynen kaldı (görünür özellik, dengeye etkisi yok).
- Sonuç (60.000 draft; C → D → bu tur): Mavi %50,1, süre 28,9 → 28,2 → 28,8, kill 24,5 → 24,3 → 25,0, kule 7,6 → 7,4 → 7,6, kuşatmayla biten %54,3 → %60,6 → %55,3, yakalanma 1,43 → 0,86 → 1,43 (ödül 498), 15. dk 5.000+ önde %79,7 → %82,5 → **%80,3 ±0,6**, 3.000-4.999 %69,3 → %71,7 → %69,3. Kimlikler Engage %54,6 · Poke %49,4 · Pick %50,1 · Koruma %50,9 · Dive %49,9 · Split %47,2. Erken comp %50,0, scale comp kurtarıyor %32,9 ✓. Ruh alınan maç %43,9, ruhu alan %66,9 ✓. Kenarda: Alistar %55,6, Hwei %54,2, Master Yi %45,5, Elise %45,4, Lucian %44,7; bilinçli Draven %42,2, Pyke %41,7.
- 5.000+ önde %80,3 sınırda ama C'yle hata payı içinde (D'nin eklediği kartopu kalktı); kabul edildi. Daha aşağı gerekirse düğme: yakalanma ihtimali (`CatchChancePerThousand`). Yeni temel bu ölçüm.

**Ejder kararı, F2 (2026-11-28, 170'lik havuz, §8.52; kullanıcı dışarıdayken Claude karar verdi)**
- Dengeli × Dengeli (savaş × savaş): denge raporu F2 öncesiyle bayt bayt aynı (10.000 draft, diff); yukarıdaki "yardım geç gelir" temeli geçerli.
- `--decisions` (10.000 draft, iki taraf yazı-tura, karar verenin kazanma oranı; satır benim, sütun rakibin seçimi):

  | Tur | Önde (1.500+): savaş / takas | Başa baş | Geride (1.500+): savaş / takas |
  |---|---|---|---|
  | 1: takasta kesin kule, iki taraf bırakınca 8 CS | %64,1 / %65,5 | %49,4 / %50,6 | %33,8 / %36,5 |
  | 2: takas kulesi kule baskısıyla, düşmezse 8 CS | %63,2 / %65,3 | %49,5 / %50,5 | %34,6 / %36,9 |
  | 3: farm 8 → 3 CS | %64,7 / %65,2 | %49,4 / %50,6 | %34,0 / %36,2 |
  | 4: rakipsiz alan alt koridoru iter (seçilen) | %64,3 / %64,4 | %49,6 / %50,4 | %35,2 / %36,1 |

  Tur 1-3'te takas her durumda biraz iyiydi (önde olanın bile savaşmasının ödülü yoktu: bu motorda önde olanın savaşı riskli, kaybederse shutdown verir). Tur 4: baskın seçenek yok, bütün hücreler ±1 puan; geride olan için takas hafif iyi. Maç başı ~3 karar.
- Açık: kararın maç sonucuna etkisi küçük (tek ejderin bu motordaki ağırlığı). Karar maçın akışını görünür değiştiriyor (savaş / rakipsiz ejder + kule / farm) ama "okuma" ödülü zayıf; ağırlığı F3'te mini savaşla yeniden ölçülecek.
- Planlar (`--plans`, 60.000 draft): varsayılanlar Split + Hızlı bitir takas iken Hızlı bitir %53,1 (kuleler kuşatmayı öne çekiyor), Split %51,6. Hızlı bitir savaşa döndü: Dengeli %48,7 · Ejder & late %49,2 · Erken baskı %50,5 · Bot baskısı %49,6 · Split %51,8 · Hızlı bitir %50,5 · İstila %49,6 ✓ (hedef %47-53). Dengeli'ye karşı uyan / uymayan: Ejder & late %54,9 / %44,2, Erken baskı %53,2 / %46,7.

**Mini savaş ve geç oyun kararı, F3 (2026-11-28, 170'lik havuz, §8.53; analiz tablosu kullanıcıya gösterilmeden, Claude kararları)**
- Gerçek oyun (`data-pipeline/07_fights.py`, 495 dereceli maç; takım savaşı: iki tarafta en az 3 kişi görünen kill zinciri, 12 sn / 2.500 birim):

  | Ölçüm | Gerçek oyun |
  |---|---|
  | Maç başı takım savaşı | 4,3 (<15 dk 603, 15-25 1.026, 25+ 521 savaş) |
  | Savaş başı kill | 2: %13,0 · 3: %37,5 · 4: %25,9 · 5: %12,9 · 6+: %10,7 (ort. ~3,8) |
  | Berabere | %20,8 |
  | Kaybedenin kill'i (kazananı belli savaş) | 0: %26,1 · 1: %55,5 · 2: %15,5 · 3: %2,5 · 4: %0,4 |
  | İlk kill'i alan kazanıyor | %75,4 ±2,0 (dönen savaş %24,6) |
  | Altında önde giren kazanıyor | 0+: %56,1 · 1.500+: %63,2 · 3.000+: %71,3 · 5.000+: %82,3 |
  | İlk düşen | top %12,7 · orman %24,3 · mid %17,5 · adc %19,0 · sup %26,5 |
  | Bütün kurbanlar | top %14,7 · orman %22,2 · mid %18,0 · adc %21,2 · sup %23,9 |
  | İlk kill'i alan | top %15,2 · orman %27,9 · mid %23,3 · adc %27,7 · sup %6,0 |
  | Kill'ler arası (medyan) | 3,1 sn |
  | Objektifi savaşı kazanan aldı | %67,6 (256 savaş) |

  Motorla en büyük fark takas: kaybeden gerçek oyunda neredeyse her savaşta kill alıyor, motorda hiç almıyordu. Altın → savaş eğrisi motorun savaş ihtimaline yakın; kazanan bu yüzden yine `FightProbability` zarıyla (denge eğrisi aynı), savaşın içi veriden.
- Ayar turları (10.000 draft; 15. dk 3.000-4.999 / 5.000+ önde, scale comp kurtarıyor, kuşatmayla biten, kill):

  | Tur | 3.000-4.999 | 5.000+ | Scale comp | Kuşatma | Kill |
  |---|---|---|---|---|---|
  | F2 sonu (temel) | %70,8 | %80,2 | %33,9 | %54,9 | 25,1 |
  | Verideki takas (%74) her takım savaşında | %67,5 | %78,6 | %37,4 | %44,0 | 29,1 |
  | Takas %60 | %67,7 | %78,3 | %37,4 | %46,2 | 28,3 |
  | Takas sadece objektif + son savaşta | %67,1 | %78,9 | %37,6 | %43,4 | 28,7 |
  | Eşit rol ağırlıkları (teşhis) | %67,6 | %78,3 | %38,2 | %43,7 | 28,7 |
  | Takassız + eşit ağırlık (eski kuralın eşdeğeri, teşhis) | %70,2 | %81,1 | %32,2 | %53,6 | 25,1 |
  | **Seçilen:** takas objektif + son savaşta, %45 (0/1/2: %55/37/8) | %68,5 | %79,7 | %36,3 | %48,4 | 27,1 |

  Teşhis: etken rol ağırlıkları değil, takas. Kaybedenin kill'i çoğu zaman önde olanın taşıyıcısını düşürüp shutdown topluyor, altın farkı sıkışıyor, kuşatma eşiğine daha az ulaşılıyor (15. dk 5.000+ önde maçlar %14 → %8-10). Motorda maç başı ~7 objektif savaşı var, gerçek oyunda 4,3 takım savaşı: aynı takas oranı toplamda ~1,6 kat birikiyor. Takas oranı bu oranla ölçeklendi (%74 → ~%45).
- Baron kararı (`--decisions`, 10.000 draft): savaş geride bile takastan ~8-10 puan iyiydi (önde %70,9 / %60,7, başa baş %53,5 / %46,5, geride %38,6 / %29,9). Baron'u rakipsiz bırakmak kuşatmayı bitiren buff'ı veriyor; kule karşılık olamıyor. Geri alındı; asıl hâli "beklet" seçeneğiyle sonraya.
- Sonuç (60.000 draft): Mavi %50,0, süre 29,6, kill 27,1, kule 7,9, kuşatmayla biten %49,1, yakalanma 1,39, shutdown 8,73; 15. dk 3.000-4.999 önde %68,3 (hedef %70-80, 1,7 puan altında), 5.000+ %79,0 ✓. Kimlikler Engage %54,4 · Poke %49,1 · Pick %50,2 · Koruma %51,0 · Dive %50,0 · Split %47,4. Erken comp %47,8 / 35'ten önce %30,2 (sınırda ✓), scale comp kurtarıyor %35,6 ±1,5 (sınırda). Ruh alınan maç %46,8, ruhu alan %64,9 (hedef %65-75, sınırda).
- Karar anları (`--decisions`, 10.000 draft): ejder önde savaş / takas %63,4 / %63,8, başa baş %50,3 / %49,7, geride %35,7 / %37,2 (geride olan için takas iyi ✓); geç oyun önde split / grup %63,3 / %64,2, başa baş %49,9 / %50,1, geride %37,0 / %35,6 (nötr). Maç başı ejder 3,12, geç oyun 0,66 karar. Baskın seçenek yok ✓; kararların maç sonucuna etkisi küçük (±1-2 puan).
- Planlar (`--plans`, 60.000 draft): Dengeli %48,9 · Ejder & late %49,0 · Erken baskı %50,4 · Bot baskısı %49,4 · Split %51,6 · Hızlı bitir %50,7 · İstila %50,0 ✓. Dengeli'ye karşı uyan / uymayan: Ejder & late %52,9 / %44,6, Erken baskı %51,5 / %48,2 (uyumun etkisi biraz küçüldü).
- **Açık (kullanıcıya):** mini savaşla bandın üstüne çıkanlar: Alistar %57,0 (önceden %55,6), K'Sante %55,6, Sejuani %55,5, Ashe %55,5, Mordekaiser %55,1; bilinçli Draven %41,8, Pyke %41,8. Veri değişikliği kullanıcı onaylı olduğu için dokunulmadı. 3.000-4.999 önde %68,3 ve ruh %64,9 sınırın hemen altında; düğme: takas oranı (`LoserKillWeights`).

**Oyun planı turları (2026-11-24, 170'lik havuz, 60.000 draft, `--plans`, §8.35)**
- Yöntem: her draft çifti rastgele bir plan çiftiyle ayna; hücre başına ~2.400 maç (±2), Dengeli'ye karşı uyum dilimleri ±2,5-3,7.
- Tur 1 (ilk değerler, bedel hep tam, kazanç ×1,25/×0,75): Split %45,6 (takım savaşı cezası, split olunca bedel iki kez); uyum görünmüyor (uyan/uymayan farkı 1-3 puan); uyum eşikleri havuza göre kaymış (Ejder & late draft'ların %44'üne, Erken baskı %14'üne uyuyordu).
- Tur 2 (kullanıcı: Split cezası kalksın, bedel de ölçeklensin, planlar ×1,5; eşikler havuz ortasına): genel %47,4-52,0; Ejder & late uyan %55,2 / uymayan %47,0 ✓; Bot baskısı %47,4 ve uyum ters; Split uyumu ters (split motorda zaten kaybettiren hamle: split yapan objektifi %35, maçı %43 alıyor; plan sıklaştırdıkça kaybettiriyordu).
- Tur 3 (kullanıcı onaylı: her plana sürekli kazanç; Split sıklık değil etkinlik; Hızlı bitir indirimi 0,375 → 0,3): bütün planlara karşı Ejder & late %51,1 · Hızlı bitir %50,6 · Erken baskı %50,3 · İstila %49,9 · Split %49,6 · Dengeli %49,4 · Bot baskısı %49,1. Dengeli'ye karşı uyan / nötr / uymayan: Ejder & late %55,2 / %51,4 / %47,0 · Erken baskı %54,2 / %50,0 / %46,4 · Hızlı bitir %51,0 / %52,6 / %49,4 · Bot baskısı %50,4 / %50,3 / %49,7 · İstila %50,1 / %52,4 / %49,8 · Split %46,9 / %50,6 / %52,4 (gürültü: uymayan Split'te splitçi yok, plan hiçbir şey yapmıyor). Deney: "zayıf splitçi de gider" kapatılınca uyan Split %48,1 (fark gürültü içinde; onaylı tanım kaldı).
- Karar (kullanıcı): tur 3 taban. Uyum iki "sürekli" planda belirgin; dört "olay planı"nda etkisi küçük. Split'i ② karar anlarında ("split / grupla") yeniden konuşmak.

**Rol temizliği (2026-11-28, kullanıcı isteği, §8.57)**
- Değişen: Hwei sup, Heimerdinger sup, Cho'Gath / Jayce / Pantheon mid, Ryze top rolden çıktı.
- 60.000 draft: genel değerler F3 sonuyla aynı (Mavi %50,1, kill 27,1, kuşatma %48,9, 15. dk 3.000-4.999 %68,6, 5.000+ %79,0, ruhu alan %64,5). Şampiyonlar: Hwei %54,7, Cho'Gath %51,0, Heimerdinger %48,2, Pantheon %47,3, Jayce %46,7, Ryze %45,5 (±1,0-1,4; hepsi bantta, Ryze ve Hwei kenara yakın, izlenecek).

**Kullanıcı maçları ve tank sorusu (2026-11-28, analiz; değişiklik yok)**
- Kullanıcı ile arkadaşının 7 maçı (4 lobi, her lobiyi tek koltuk süpürdü: kullanıcının "hepsini ben kazandım"ı tutarlı). Kazanan 10. dk'da 7 maçın 6'sında, 15. dk'da 6'sında altında öndeydi; objektifte 6'sında önde (biri eşit). Sadece bir taraf draft'a uyan plan seçtiğinde (diğeri Dengeli: muhtemelen 20 sn'de seçemedi) uyan taraf 3/3 kazandı. Tank sayısı belirleyici değil: kazananın tankı 2 maçta fazla, 3'ünde az, 2'sinde eşit; iki maçta kazanan frontline eksik cezası (K10) yedi. Son savaş zarı %54-72: kazanan çoğu zaman öndeyken bile yazı-turadan biraz iyi.
- 120.000 maçta (rol temizliği ölçümü): sınıf ortalaması tank %51,9 · enchanter 50,3 · fighter 50,2 · mage 49,5 · marksman 49,3 · assassin 48,4; ilk 12 şampiyonun 7'si tank (Sejuani, Alistar, K'Sante, Nautilus, Zac, J4, Maokai; Thresh yarı). `fl` etiketi 0/1/2/3 → %49,3 / 50,1 / 51,0 / 52,5. Kimlik: Engage %53,7 en üstte (Poke'a karşı %56,1). Kural etkisi: K10 (frontline eksik, savaş başına −4,7-5 puan) ve K5 (engage) en güçlü takım kuralları; kural farkı büyüdükçe %51 → %65.
- Okuma: tank / frontline hafif fazla ödüllü (ceza K10 sabit ve büyük, engage K5 de tanklarda), ama oyunun kaderini asıl belirleyen erken altın: koridor kuralları (K1-K4) + ilk savaşlar, sonra kartopu (15. dk 5.000+ → %79). Açık: tank / K10 ayarı kullanıcı onayıyla; geride olanın dönüş yolları (§8.57 sırası: ejder takası split, kuşatma tipleri).

**Ejder takasında bölünme (2026-11-28, kullanıcı isteği, §8.59)**
- Aynı seed; `--decisions` 10.000 draft, `--plans` 20.000 draft. Eski motor tabanı: takas başına kule 0,38 (hiç %61,6, bir %38,4); ejder matrisi önde savaş / takas %62,6 / %62,9, başa baş %49,7 / %50,3, geride %36,5 / %38,0; Split planı %51,8.

  | Tur | Takas başına kule (0 / 1 / 2+) | Önde S / T | Geride S / T | Split planı |
  |---|---|---|---|---|
  | Bölünme, tam ihtimal | 0,54 (%53 / 41 / 6) | %62,7 / %63,8 | %35,4 / %38,1 | %53,8 |
  | + takas kulesi ×0,8 | 0,43 (%61 / 35 / 4) | %63,2 / %64,9 | %35,5 / %36,5 | %53,7 |
  | Tam ihtimal + bütün takım meşgul (teşhis) | 0,60 | %65,2 / %61,7 | %37,4 / %35,7 | %44,3 |
  | **Seçilen:** tam ihtimal + ortadaki grup meşgul | 0,55 (%52 / 41 / 7) | %63,3 / %63,9 | %35,8 / %37,0 | %51,4 |

- Teşhis: Split'i şişiren takas anındaki kule değildi (×0,8'le kule eskiye indi, Split yine %53,7): takas eden takımın karar ile ejder arasındaki iki dakikada aldığı kule eskisine göre +0,15'ti, 0,04'ü takas anında; kalanı ortadaki grubun boş ortada anlatıcının koridor fırsatlarından. Ortadaki grup ejder anına kadar meşgul sayılınca kayboldu. Bütün takımı meşgul saymak farmı da kesti (aşırı).
- Puansız takas kulesi de denendi: sonuç bit bit aynı (puan v2'den beri karara girmiyor, sadece dökümde); geri alındı.
- Sonuç: takas daha çok kule getiriyor ve iki koridorda şansı var, altın farkı kule altınından fazla kapanmıyor; baskın seçenek yok (hücreler eskisiyle ±1).

**Kuşatma tipleri (2026-11-28, 170'lik havuz, §8.61; kullanıcı isteği "geride olanın dönüş yolu", ayar Claude kararı)**
- Temel (rol temizliği + ejder takasında bölünme sonrası, 10.000 draft): kuşatmayla biten %48,5, süre 29,7, 15. dk 3.000-4.999 / 5.000+ önde %69,0 / %78,8, erken comp 35'ten önce bitiriyor %29,2, scale comp kurtarıyor %36,1.
- Ayar turları (10.000 draft):

  | Tur | Kuşatma | Süre | 3.000-4.999 | 5.000+ | Erken comp bitiriyor | Scale comp kurtarıyor |
  |---|---|---|---|---|---|---|
  | Kapı her zaman ayrı (+ karşı atak) | %34,5 | 31,8 | %64,0 | %73,0 | %20,0 | %44,8 |
  | Karşı atak kapalı (teşhis) | %35,2 | 31,8 | %64,4 | %73,6 | %20,7 | %43,6 |
  | Kapı eşiği ×0,7 | %36,7 | 31,6 | %65,0 | %72,9 | %20,9 | %44,7 |
  | Kapıdan sonra bekleme 1 dk | %39,1 | 31,1 | %65,5 | %74,2 | %23,7 | %42,0 |
  | Süper minyon: bitirmede saldırana d +4 / +8 | %37,0 / %39,2 | 31,6 / 31,4 | %64,9 / %65,7 | %74,7 / %75,8 | %21,5 / %23,2 | %43,1 / %42,2 |
  | Kapıda savunanın en fazla 2'si ayaktaysa Nexus'a yürür | %41,1 | 30,8 | %66,4 | %75,6 | %24,0 | %40,9 |
  | **Seçilen:** en fazla 3'ü ayaktaysa yürür + kapıdan sonra 2 dk | %45,1 | 30,1 | %67,5 | %76,9 | %27,6 | %37,0 |
  | Seçilen + süper minyon d +4 | %46,6 | 30,0 | %68,1 | %77,9 | %28,1 | %36,7 |

  Teşhis: karşı atağın payı küçük (görünür geri dönüş aracı, kaldı); asıl etki maçı bitirmek için iki savaş kazanma şartı. Seçilen hâlde kapı kuşatmasını dar kazanan (savunanın 4-5'i ayakta) bitiremiyor; savunanı dağıtan bitiriyor. Süper minyon bonusu ayrı bir kural olduğu ve sonucu belirgin değiştirmediği için alınmadı. İkinci seed'de (seed 2) aynı yön: 5.000+ %79,2 → %77,5, scale comp %33,5 → %35,8.
- Sonuç (60.000 draft; F3 sonu → bu tur): Mavi %50,1, süre 29,6 → 30,1, kill 27,1 → 27,7, kule 7,9 → 8,6, kuşatmayla biten %49,1 → %45,4, throw 0,37; 15. dk 3.000-4.999 önde %68,3 → **%67,3** (hedef %70-80, altında), 5.000+ %79,0 → **%77,4** ✓, scale comp kurtarıyor %35,6 → **%36,9 ±1,6** (hedef %25-35, hafif üstünde), erken comp kazanıyor %47,6, 35'ten önce bitiriyor %30,2 → %28,2 (hedef %30-45, hafif altında). Ruh alınan %49,6, ruhu alan %64,1. Kimlikler Engage %53,6 · Poke %49,6 · Pick %49,7 · Koruma %51,1 · Dive %49,8 · Split %47,8.
- Bilinçli: geri dönüş istendiği için kartopu hedef bandın alt kenarına indi (3.000-4.999 %67,3, scale comp %36,9). Daha az geri dönüş istenirse düğmeler: `GateRunOnMaxDefenders` 3 → 4 (kapıda 1 ölü yeter), `AfterGateCooldownMinutes` 2 → 1.
- Karar anları (`--decisions`, 10.000 draft): ejder önde savaş / takas %63,6 / %62,5, başa baş %49,9 / %50,1, geride %36,3 / %37,6; geç oyun önde %63,5 / %63,8, geride %37,2 / %35,4. Baskın seçenek yok ✓.
- Planlar (`--plans`, 60.000 draft): Dengeli %49,7 · Ejder & late %49,9 · Erken baskı %50,0 · Bot baskısı %49,2 · Split %50,8 · Hızlı bitir %50,9 · İstila %49,5 ✓. Dengeli'ye karşı uyan / uymayan: Ejder & late %55,2 / %43,0, Erken baskı %52,0 / %46,8.
- Şampiyonlar: üstte Sejuani %55,7, Orianna %55,3, Alistar %55,2, Hwei %55,0, K'Sante %54,9 (tanklar: sıradaki adım tank ayarı).

**Tank ayarı: K10 hafifledi (2026-11-28, 170'lik havuz, §8.62; kullanıcı: "tank ayarını hafif kısabilirsin", değer Claude kararı)**
- K10 frontline eksik cezası (30.000 draft, sınıf ortalaması maç sayısıyla ağırlıklı):

  | K10 (normal / rakip en ≥ 4) | Tank | fl 0 / 3 | Engage | Engage vs Poke | Scale comp |
  |---|---|---|---|---|---|
  | −3 / −4 (eski) | %51,9 | %49,4 / %52,2 | %54,0 | %56,5 | %37,9 |
  | −2,5 / −3,5 | %51,7 | %49,5 / %52,0 | %53,9 | %56,3 | %38,0 |
  | −2 / −3 | %51,5 | %49,6 / %51,8 | %53,7 | %56,1 | %38,1 |
  | **Seçilen:** −2,5 / −3 | %51,5 | %49,6 / %51,8 | %53,7 | %56,0 | %38,1 |

  "Hafif" için en küçük değişiklik: −2 / −3 ile aynı etki, temel ceza daha az oynadı.
- Sonuç (60.000 draft): tank %51,9 → %51,5 · enchanter 50,6 · fighter 50,2 · mage 49,7 · marksman 49,4 · assassin 48,8; `fl` 0/1/2/3 → %49,5 / 50,3 / 50,6 / 52,1. İlk 12'de tank 7 → 5 (Sejuani %55,2, Alistar %54,7, K'Sante %54,4, Nautilus %54,0, Zac %53,8). Engage %53,6 → %53,3. Genel değerler kuşatma tipleri turuyla aynı (süre 30,1, kuşatma %45,3, 15. dk 5.000+ %77,2, scale comp %36,9). Planlar %49,3-50,8 ✓.
- Kenarda: Lucian %44,0, Elise %44,3 (önceki ölçümlerde de %44-45; gürültü + bilinen), Draven %41,9 ve Pyke %41,8 bilinçli.

**Baron'un zamanı (2026-11-28, 170'lik havuz, §8.63; kullanıcı fikri, değerler Claude kararı)**
- Sabit 23. dakika (22:30) yerine 21-26. dakika: dakika başı %30 iki takım savaşı, yoksa 42. sn'de sayı üstünlüğü olan başlar, 26'da kesin. 60.000 draft, tank ayarı sonrası → bu tur:

  | Ölçüm | Sabit Baron | Rastgele Baron |
  |---|---|---|
  | Baron alınan maç / ortalama dakika | ölçülmedi / 22,5 (sabit) | %89,0 / 22,9 |
  | Sayı üstünlüğüyle başlanan / Baron'u alan kazanıyor | — | %27,7 / %68,0 |
  | 24. dakikada biten maç | %20,1 | %6,5 |
  | Kuşatmayla biten / süre | %45,3 / 30,1 | %44,6 / 30,3 |
  | 15. dk 3.000-4.999 / 5.000+ önde | %67,3 / %77,2 | %66,1 / %76,6 |
  | Erken comp 35'ten önce bitiriyor / scale comp kurtarıyor | %28,1 / %36,9 | %26,7 / %37,8 |

- Teşhis (60.000 draft): sayı üstünlüğü kapalı (sadece rastgele savaş) 5.000+ %77,5, scale comp %37,5, erken comp %26,9; savaş ihtimali %50 (Baron daha erken, 22,2) %76,5 / %38,0 / %26,9; kapıdan sonra bekleme 1 dk %76,9 / %37,4 / %27,1. Kaymanın kaynağı sayı üstünlüğü değil, Baron'un sabit dakikasının kalkması: eskiden önde olan 23'te Baron'u alıp 24'te buff'la (eşik yarıya) kuşatmaya giriyordu (maçların %20'si 24. dakikada bitiyordu). Bu kalıp gitti, bitişler 22-28'e yayıldı.
- Rakipsiz Baron (2+ sayı üstünlüğünde) ilk turda vardı (Baron'ların %3,8'i); çıkarıldı (DESIGN §1).
- Planlar (`--plans`): Dengeli %49,4 · Ejder & late %50,0 · Erken baskı %49,5 · Bot baskısı %49,3 · Split %50,9 · Hızlı bitir %51,1 · İstila %49,8 ✓. Karar anları (`--decisions`): ejder hücreleri ±1 (önde %62,9 / %63,1, geride %37,0 / %37,0), geç oyun önde %65,7 / %65,6, geride %33,7 / %35,0 ✓; maç başı geç oyun kararı 0,69 → 0,77 (maçlar biraz uzadı).
- **Açık (kullanıcıya):** üç adım (kuşatma tipleri, K10, Baron) birlikte geri dönüşü artırdı: F3 sonu → şimdi 15. dk 3.000-4.999 önde %68,3 → %66,1 (hedef %70-80), 5.000+ %79,0 → %76,6 ✓, scale comp kurtarıyor %35,6 → %37,8 (hedef %25-35), erken comp 35'ten önce bitiriyor %30,2 → %26,7 (hedef %30-45). İstenen yön (geride olanın dönüş yolu) ama iki ölçü bandın 2-3 puan dışında. Geri almak istenirse düğmeler: `GateRunOnMaxDefenders` 3 → 4 (kapıda 1 ölü yeter), Baron buff'ının süresi (`BaronBuffSeconds` 180) ya da kuşatma eşiği.

**Savaş sonrası ve ace kararları (2026-11-28, 170'lik havuz, §8.64; Claude kararı)**
- Varsayılanla (kuleye dön, reset) denge raporu öncekiyle bayt bayt aynı (10.000 draft, diff). `--decisions` (yazı-tura; tek taraflı kararda sadece seçenin gözünden):

  | Tur | Maç başı | Önde: kovala / kule | Başa baş | Geride | Ace maç başı | Ace önde: bitir / reset | Başa baş | Geride |
  |---|---|---|---|---|---|---|---|---|
  | Kovala %45, tam ace, yürüyüş 20 sn (10.000) | 1,16 | %75,0 / %74,2 | %66,8 / %63,4 | %54,6 / %53,8 | 0,01 | (12 / 13 karar) | | |
  | Kovala %40, ace = en fazla 1 ayakta (10.000) | 1,09 | %75,2 / %74,7 | %64,5 / %62,8 | %55,5 / %53,1 | 0,06 | %92,8 / %84,9 | %87,8 / %72,3 | %76,4 / %64,3 |
  | Aynı, 20.000 draft | 1,11 | %74,3 / %75,2 | %64,2 / %64,1 | %54,9 / %53,2 | 0,06 | %91,0 / %80,7 | %84,6 / %73,0 | %82,5 / %65,2 |
  | **Seçilen:** + bitirme yürüyüşü 28 sn (20.000) | 1,11 | aynı | aynı | aynı | 0,06 | %84,2 / %80,7 | %75,8 / %72,9 | %75,2 / %63,2 |

  Kovala / kule baskın değil (±1-2). Bitir önde ve başa başta hata payında; geride olan için +12 (ace geride olanın geri dönüş fırsatı). Savaş sonrası kararının kazananı önde olsa da sonucu ~%64-75: karar kazananın kararı.
- Planlar (`--plans`, 60.000 draft; Hızlı bitir ace'de bitirir): Dengeli %49,3 · Ejder & late %50,0 · Erken baskı %49,5 · Bot baskısı %49,2 · Split %50,9 · Hızlı bitir %51,3 · İstila %49,8 ✓.

**Kapıda 1 ölü yeter (2026-11-28, 170'lik havuz, §8.65; kullanıcı kararı)**
- Kullanıcı (f) için "biraz geri al" dedi: `GateRunOnMaxDefenders` 3 → 4 (kapı kuşatmasını kazanan, savunanın en az 1'i düştüyse durmadan Nexus'a yürür). 60.000 draft:

  | Ölçüm | Önce (§8.64) | Kapıda 1 ölü |
  |---|---|---|
  | Süre / kuşatmayla biten | 30,3 / %44,6 | 29,9 / %47,5 |
  | Kill / kule / throw | 27,9 / 8,6 / 0,36 | 27,4 / 8,4 / 0,34 |
  | 15. dk 3.000-4.999 / 5.000+ önde | %66,1 / %76,6 | %67,0 / %77,8 |
  | Erken comp 35'ten önce bitiriyor / scale comp kurtarıyor | %26,7 / %37,8 | %28,9 / %36,0 ±1,6 |
  | Baron alınan / alan kazanıyor | %89,0 / %68,0 | %87,8 / %69,3 |

- İki ölçü bandın kenarına geldi (scale comp hata payıyla bantta, erken comp 1 puan altında); "biraz" için yeterli. Daha fazlası gerekirse sıradaki düğme `AfterGateCooldownMinutes` 2 → 1 (kuşatma tipleri turunda scale comp kurtarmayı %42,0'a çıkarıyordu, ama o turda eşik 3'tü).
- Sınıflar: tank %51,5 (aynı) · enchanter 50,6 · fighter 50,2 · mage 49,8 · marksman 49,4 · assassin 48,7; `fl` 0/1/2/3 → %49,6 / 50,1 / 50,6 / 52,1. Engage %53,1.
- Planlar (`--plans`): Dengeli %49,2 · Ejder & late %49,7 · Erken baskı %49,8 · Bot baskısı %49,3 · Split %50,9 · Hızlı bitir %51,3 · İstila %49,7 ✓.
- Karar anları (`--decisions`, 20.000 draft): ejder önde savaş / takas %63,4 / %63,1, başa baş %50,2 / %49,8, geride %36,4 / %37,1; geç oyun önde %65,8 / %65,6, geride %34,2 / %34,4; savaş sonrası önde kovala / kule %77,1 / %77,0, başa baş %66,4 / %65,1, geride %55,0 / %52,9; ace bitir / reset önde %82,5 / %81,0, başa baş %83,8 / %75,7, geride %81,5 / %60,1 ✓ (maç başı 3,20 + 0,74 + 1,08 + 0,06).
- Kullanıcının aynı turdaki kararları: takas oranı motorda %45 kalsın (gerçek %74; mini savaş), maç başı ~5,1 karar kalsın, Claude'un §8.61-8.64 değerleri (kapı bekleme 2 dk, rakipsiz Baron yok, K10 −2,5 / −3, kovala %40 + %10 × fark, ace = en fazla 1 ayakta, yürüyüş 28 sn) onaylı.

## Konumlu simülasyon (adım 3, 2026-12-01, §8.72)

60.000 draft (seed 1). Önceki ölçüm (§8.65) → şimdi:
- Mavi %50,1 → %50,7 ±0,3 (recall takvimi düzeltilmeden %51,2; kalan küçük taraf farkı izleniyor), süre 30,1 → 30,9 dk, kill 27,7 → 23,9, kule 8,6 → 7,3, kuşatmayla biten %45,4 → %42,4.
- 15. dk 3.000-4.999 önde %67,3 → %66,6 (hedef %70-80, altında), 5.000+ %77,4 → %76,6 ✓. Ruhu alan %66,6 ✓.
- **Erken comp kazanıyor %47,6 → %42,9; 35'ten önce bitiriyor %28,2 → %22,4 (hedef %30-45); scale comp kurtarıyor %36,9 → %40,4 (hedef %25-35).** Konumlu dünya erken comp'u zayıflattı: gank kurban yoksa boşa gidiyor, kuşatma objektif öncesi yapılamıyor, savaşa yetişemeyen ölmüyor (kill azaldı).
- Kimlikler: Engage %53,1 · Poke %49,4 · **Pick %46,9** (yakalanma artık buluşma ister) · Koruma %52,0 · Dive %49,9 · Split %48,5 · Karma %47,9.
- Denge turu açık: erken comp ve Pick (kullanıcıyla).

## Erken comp denge turu (konumlu simülasyon, 2026-12-02, §8.73)

**Teşhis** (eski motor `7069934` ile aynı seed yan yana; belirgin erken comp maçlarında):
- Önde olunca kazanma neredeyse aynı (15. dk 3.000+ önde %64,4 → %60,7), ama 3.000+ öne geçtiği maç %39,4 → %30,6. 15. dk farkı 2.107 → 1.609. Koridor kill'i (15'ten önce) 2,15 → 1,20.
- Gank: 15. dk'dan önce 24.000 denemenin sadece %58'i sonuçlanıyordu. Kurban başlarken koridorunda değil %20 (çoğu recall / ölüm dönüşü, evinden 3 sn'den uzak), varışta kurban çağrıya gitmiş %10, ormancı meşgul %10, diğer %2.
- Farm: 14. dk CS 102 → 73 (gerçek 111). Dilimde koridorda olmayan CS kesmiyor; taban oran (%70) "hiç ayrılmayan" dünyaya göre ayarlıydı.
- Kule: 20'den önce düşen kule −%11 (sayı üstünlüğüyle −%43, boş koridor −%12 ve yürüyüşte %17 kayıp, poke −%31; savaş sonrası aynı). Altın farkı yeterli dakikaların %55'inde kapı yok (eskiden %43).
- Kuşatma: 16-24. dk çağrılan kuşatma 9.652 → 6.978 (10.000 draft). Kazanma ihtimali aynı (~%60), kazanılan kapı kuşatmasının hemen hepsi maçı bitiriyor; ama sayı az. Objektif engeli uygun dakikaların %25'i (yeni "sonraki dakikada objektif" kuralı %9).

**Turlar** (60.000 draft, seed 1; erken comp kazanıyor / 35'ten önce bitiriyor / ezilen scale comp kurtarıyor / 15. dk 5.000+ önde):

| Adım | Erken comp | 35'ten önce | Scale comp | 5.000+ |
|---|---|---|---|---|
| Eski motor (`7069934`) | %47,3 | %28,9 | %36,0 | — |
| Konumlu taban (§8.72) | %42,9 | %22,4 | %40,4 | %76,6 |
| A ormancı kollar + farm %95 | %43,1 | %22,3 | %42,5 | — |
| + kule baskısı + erken kuşatma | %43,8 | %25,9 | %40,3 | %76,9 |
| + savunma avantajı 3 → 2 (E) | %44,0 | %26,5 | %39,8 | %77,3 |
| (ölçüm: savunma avantajı 0) | %44,6 | %27,5 | %39,0 | %78,2 |
| **+ eşik eğimi 750 → 400 (F), son** | **%44,4** | **%27,0** | **%38,7** | **%78,1** |

- Not: 10.000 draft'ta erken comp maçı ~1.400, hata payı ±2,6: bu turda ilk okumalar (A tek başına) gürültüydü. Erken comp kararları 60.000 draft'la (±1,0).
- Son ölçümün diğerleri: Mavi %50,7 ±0,3, süre 30,1 dk, kill 24,2, kule 7,6, kuşatmayla biten %48,8, 14. dk CS 98,3, 15. dk 3.000-4.999 önde %67,4 (hedef %70-80, altında, konumludan önce de ~%67). Kimlikler Engage %53,3 · Pick %47,7 · Split %48,4 (diğerleri bantta). Bitişler 17-20. dakikaya da yayıldı (%6,5).
- Okuma: her düğme ~0,5 puan; kalan ~3 puan konumlu dünyanın genel bedeli (yetişemeyen savaşa girmez, kule yürüyerek, gank'ın bir kısmı hâlâ boşa). Ezilen scale comp %38,7 genişletilmiş bantta (%25-40, faz D tur 2). Erken comp %44,4 izlemede: Pick turundan sonra hâlâ %45'in altındaysa veriye (erken şampiyonların `e` değerleri, erken güç eğrisi) bakılacak.
- Taraf farkı: eşit test takımlarında Mavi üst 14. dk'da melee aynada ~4 CS önde (§8.72'den beri ~3, farm ayarıyla ×1,36); Mavi %50,7 ile uyumlu, izleniyor (`LaneRulesTests` 5'te sınır).

## Kule kuralı (2026-12-09, §8.74)

60.000 draft (seed 1). Ayaktaki rakip kule geçiş yolu değil + kuşatma çağrıdaki koridordan. Erken comp turunun son ölçümü (§8.73) → şimdi:

| Ölçüm | §8.73 | Kule kuralı |
|---|---|---|
| Mavi | %50,7 ±0,3 | %50,7 ±0,3 |
| Süre / kill / kule | 30,1 dk / 24,2 / 7,6 | 30,0 dk / 24,0 / 7,6 |
| Kuşatmayla biten | %48,8 | %49,5 |
| 15. dk 3.000-4.999 / 5.000+ önde | %67,4 / %78,1 | %67,5 / %78,1 |
| Erken comp / 35'ten önce / ezilen scale comp | %44,4 / %27,0 / %38,7 | %44,5 / %27,2 / %38,0 |
| Engage / Pick / Split | %53,3 / %47,7 / %48,4 | %53,5 / %47,5 / %48,4 |

- Okuma: bütün farklar hata payının içinde. Kural yürüyüşlerin %2,6'sını değiştirdi, rakip ormana kule dibinden giden yollar nehirden ~5 sn uzuyor; bu sonuçlara yansımıyor. Denge ayarı gerekmiyor.
- Şampiyonlarda kenar: Orianna %56,0 ±1,3, Alistar %55,3, Seraphine %55,1; Shaco %44,3, Nidalee %45,3 (Pyke ve Draven bilinçli). Orianna faz H turunda bantta getirilmişti, şimdi üst kenarın biraz dışında: izleniyor (tek ölçüm, hata payı ±1,3).

## Pick turu (2026-12-12, §8.75)

60.000 draft (seed 1). Objektif öncesi pusu kurbanın çukura giden yolunda (ara durak ya da çukurun başı), karar savaştan 24-30 sn önce. Kule kuralı (§8.74) → şimdi:

| Ölçüm | Kule kuralı | Pick turu |
|---|---|---|
| Mavi | %50,7 ±0,3 | %50,7 ±0,3 |
| Süre / kill / kule | 30,0 dk / 24,0 / 7,6 | 30,0 dk / 24,3 / 7,6 |
| Kuşatmayla biten | %49,5 | %49,5 |
| 15. dk 3.000-4.999 / 5.000+ önde | %67,5 / %78,1 | %67,7 / %78,0 |
| Erken comp / 35'ten önce / ezilen scale comp | %44,5 / %27,2 / %38,0 | %45,9 / %28,2 / %37,1 |
| Engage / Pick / Split | %53,5 / %47,5 / %48,4 | %53,0 / %49,4 ±0,7 / %48,4 |

- Okuma: Pick bantta (%47-53). Eksik olan buluşmaydı: eski yerde (avcının ormanı) zarı tutan pusuların %75'i buluşamıyordu. Eşleşmeler: Pick vs Split %52,2, vs Koruma %48,1, vs Dive %48,6, vs Poke %48,9; Engage vs Pick %55,2. Maç başı yakalanma 1,14.
- Erken comp %45,9: %45'in üstünde, plan gereği `e` değerlerine bakılmadı. 35'ten önce bitirme %28,2, hedefin (%30-45) biraz altında, izleniyor. Diğerleri hata payında.
- Şampiyonlarda kenar: üstte Sejuani %55,5 ±1,3, Alistar %54,7, Seraphine %54,5 (Orianna %56,0 → %54,3); altta Pick şampiyonları hâlâ kenarda: Blitzcrank %46,4, Nidalee %45,7, Shaco %45,2, Elise %45,1, ayrıca Ryze %45,1, Lucian %46,0 (Pyke %41,2 ve Draven %43,6 bilinçli). Kimlik dengelendi; şampiyon tek tek ayrı konu.

## Şampiyon kenarları (2026-12-12, §8.76)

60.000 draft (seed 1), faz H yöntemi: her şampiyona oyun bilgisine dayanan tek değişiklik, önce geçici havuzda (`--champions`), onaydan sonra `champions.json`'a.

**Elise ve Nidalee (kullanıcının teşhisi: geç oyunda fazla düşüyorlar, erkenleri çok güçlü).** İki senaryo, ikisinde de toplam güç +1:

| | Pick turu | A: `l` 3 → 4 | B: `e` 9 → 8, `l` 3 → 5 |
|---|---|---|---|
| Elise | %45,1 ±1,3 | %46,8 | %47,4 |
| Nidalee | %45,7 ±1,3 | %47,0 | %47,0 |
| Erken comp / 35'ten önce | %45,9 / %28,2 | %46,1 / %28,3 | %46,3 / %28,5 |

- Teşhis doğru: geç güç ikisini de ~1,5-2 puan kaldırdı; `e` 9 → 8 bir şey kaybettirmedi (e9'un dokuzuncu puanı motorda az iş görüyordu). A ile B hata payında aynı; kullanıcı B'yi seçti (profil gerçeğe daha yakın).

**Diğer kenarlar** (B'nin üstüne, hepsi birlikte):

| Şampiyon | Değişiklik | Önce → sonra | Neden |
|---|---|---|---|
| Sejuani | `pick` 2 → 1 | %55,5 → %53,9 | ulti takım savaşı girişi, tek kişiyi yakalama aracı değil (Orianna'daki "her etiketten biraz") |
| Alistar | `dis` 2 → 1 | %54,7 → %54,2 | headbutt-pulverize hem `peel` 3'te hem `dis` 2'de sayılıyordu; etkisi küçük, yüksekliğin asıl kaynağı değil |
| Ryze | `en` 0 → 1 | %45,0 → %46,6 | ulti (realm warp) takımı kanattan savaşa sokar |
| Shaco | `dis` 0 → 1 | %45,3 → %46,3 | kutuların korkutması girişi bozar |
| Lucian | `l` 5 → 6 | %45,9 → %47,7 | Elise'le aynı teşhis: koridor zorbası, geç oyunda fazla düşüyordu |

- Genel tablo aynı: Mavi %50,7, süre 30,0, kill 24,3, erken comp %46,5 / 35'ten önce %28,7, ezilen scale comp %36,9, Engage %53,0 · Pick %49,4 · Split %48,4, 15. dk 3.000-4.999 / 5.000+ önde %67,8 / %78,0.
- Sonrası: Pyke %41,2 ve Draven %43,4 (bilinçli) dışında bütün şampiyonlar %46,0-54,6. Üst kenar Lissandra %54,6, Seraphine %54,5, Orianna %54,3; alt kenar Graves / Teemo %46,0 (hata payında bantta).

## Draft'ın ağırlığı (2026-12-12, ölçüm; tasarım açık)

Kullanıcının arkadaşının yorumu: "bir süre sonra hangi şampiyonu seçtiğimin pek önemi yokmuş gibi, şansa bağlı". Ölçüm aracı geçici (scratchpad, motorun public API'si; repoya girmedi). Havuz: şampiyon kenarları turundan sonra.

- **Bütün draft** (1.000 rastgele draft × 50 seed × 2 ayna = 100.000 maç): draft'ın gerçek kazanma ihtimalinin SS'si 8,4 puan (gürültü düzeltilmiş). İki rastgele draft'tan iyisi tipik %56-57; ~%23'ünde %60+, ~%7'sinde %65+.
- **Tek pick** (100 draft, bir yuvaya o roldeki ~39 şampiyonun hepsi, aynı zarlar; en iyi / en kötü zarların yarısıyla seçilip öbür yarısıyla ölçülür): seçimin gerçek etkisi SS 2,8 puan; en iyi seçim ortalamaya göre +3,3, en kötü −3,2 (alt sınır; gerçek tavan ~±5-6). Top 3,4 · Jungle 3,2 · Mid 2,5 · Bot 2,0 · Support 2,8.
- **Koridor zinciri** (400 draft × 25 seed × 2 = 20.000 maç):
  - Koridor → maç çalışıyor: 14. dk o koridorda 500-1.500 önde %59-60, 1.500+ önde %62-69 (top / mid / bot).
  - Draft → koridor kopuk: 14. dk koridor farkının SS'si top 641 / mid 1.000 / bot 1.338 altın, draft'tan gelen kısmı 215 / 373 / 375 (draft payı %11 / %14 / %8); geri kalanı zar (dakika gürültüsü 0,8, gank, sürpriz).
  - K1 (top'ta range'li vs mesafe kapatamayan melee): 14. dk +233 altın, maçı %48,5 kazanıyor.
- Okuma: oyuncunun elindeki kol neredeyse sadece draft; tek pick ~3 puan ve koridorda draft payı ~%10 olunca sonuç şans gibi hissediliyor. Kullanıcının kararı: kural ağırlıkları ve counter pick güçlenecek; asıl mekanik altın farkı (counter → koridor → altın → takım), son savaş durumdan ve şanstan. Görünürlük şimdilik yok.

## Koridor eşleşmesi (2026-12-12, §8.77)

Draft'ın ağırlığının 1. adımı. K1 counter tablosundan (counter +0,4/dk, sert +0,8/dk, dk < 14), K3 ve K4 kalktı. Ölçüm aracı aynı geçici araç (aynı zarlar, tablolu ve tablosuz motor).

- **Koridor, kademeye göre** (14. dk o koridorda altın farkı; koridoru önde bitirme; maçı kazanma):
  - Sert counter: top +800 / mid +820 / bot +1.135 altın; koridor önde %87 / %78 / %76; maç %57 / %55 / %58,5.
  - Counter: +390 / +320 / +380 altın; maç ~%52-54.
- **Bilerek counter pick** (o roldeki adaylardan rakibe counter olanı vs rastgele, aynı zarlar): top +4,5, mid +3,4, adc +2,2, destek +3,7 puan; ortalama +3,4. Sert counter varsa +3,8 ile +5,8. Eskiden tek pick ~+3 idi; şimdi counter pick'in üstüne ayrıca geliyor.
- **Bütün draft:** gerçek kazanma ihtimalinin SS'si 8,4 → 8,6; tek pick SS 2,8 → 3,0.
- **60.000 draft:** Mavi %50,7, ortalama 30,0 dk, 24,4 kill. K1 ortalama 356 altın (eskiden 93), net K1 üstünlüğü olan taraf %52,9 (eskiden %49,0). Kimlikler aynı; erken comp %46,3, 35'ten önce %28,6; scale comp geri dönüşü %38,0; 15. dk 3.000-4.999 önde %68,1, 5.000+ önde %78,5. Şampiyonlar: Alistar ve Lissandra %54,6 üstte; altta %46,1-46,4 (Graves, Blitzcrank, Pantheon, Shaco, Jayce, Akshan, Viego, Renekton, Teemo); Draven %43,4, Pyke %41,9 (bilinçli).
- Okuma: zincir artık işliyor (counter → koridor → altın → maç) ama koridoru %90'a itmiyoruz: sert counter bile koridorun ~%20'sini rakibe bırakıyor, geride olanın şansı duruyor (§1). Öneri hedefi (counter koridoru %65-70, 14. dk +600-900) sert counter'da tuttu, düz counter'da altında. Sonraki adım: takım savaşı kuralları (K5-K14) ağırlıkları; altın → güç kartopuna gerekirse dokunulur.

## Takım savaşı kuralları (2026-12-12, §8.78)

Draft'ın ağırlığının 2. ve 3. adımı. 60.000 draft, seed 1. "Kural farkı" ekseni ölçeksiz (her senaryoda aynı draft'lar).

**Ölçek** (kullanıcı ×1,5'i seçti):

| Kural farkı | ×1 | ×1,25 | ×1,5 | ×2 |
|---|---|---|---|---|
| 2 / 4 | %52,6 / %56,0 | %53,4 / %57,9 | %54,3 / %59,9 | %56,3 / %63,6 |
| 6 / 8 / 10 | %60,0 / %62,0 / %66,1 | %62,6 / %66,0 / %69,5 | %65,0 / %69,3 / %73,8 | %70,9 / %76,1 / %80,6 |
| Bant dışı şampiyon (%45-55) | 2 | 6 | 19 | 39 |
| Engage / Pick / Split | %53,0 / %49,4 / %48,7 | %54,1 / %48,8 / %48,0 | %55,5 / %48,2 / %47,3 | %57,7 / %46,7 / %46,1 |

Mavi, süre, kill, altın farkı → kazanma, erken comp, scale comp: hepsi hata payında aynı (ölçek draft'ın payını büyütür, geride olanın şansına dokunmaz).

**Denge turu** (hepsi ×1,5 üstüne):

| Senaryo | Fark 4 / 6 | Bant dışı (Pyke, Draven dahil) | Engage | Üst / alt kenar |
|---|---|---|---|---|
| ×1,5 | %59,9 / %65,0 | 19 | %55,5 | Alistar %57,9, Galio, Lissandra, Zac / Akshan %43,9, Viego, Graves |
| S1: K10 −1,5 / −2 | %59,5 / %65,0 | 14 | %55,1 | Alistar %57,2 / Akshan %44,4 |
| **S2: S1 + K5 tavanı 3 (seçildi)** | %59,5 / %64,6 | 12 | %54,3 | Alistar %56,4, Seraphine, Lissandra, Orianna %55,6-55,7 / Akshan %44,6, Viego, Graves %44,9 |
| S3: S2 + K8 dive 0,75 | %59,8 / %65,2 | 15 | %54,3 | Pick %47,7'ye düştü, alttakilere yaramadı |
| S4: S2 + K9 bonusu 1,5 | %59,7 / %64,7 | 11 | %54,3 | S2 ile hata payında aynı (değer katmıyor, alınmadı) |
| S5: S4 + peel silme %75 | %59,7 / %65,1 | 13 | %55,4 | Engage yine yükseldi |

S2'de: Mavi %50,6, süre 29,9, erken comp %46,3 / 35'ten önce %28,9, scale comp kurtarıyor %37,5, 15. dk 3.000-4.999 önde %68,4, 5.000+ %79,0. Kimlikler %47,1 (Karma) - %54,3 (Engage); Engage vs Poke %57,0.

**Draft'ın ağırlığı, baştan sona** (geçici ölçüm aracı, aynı zarlar):

| | Başlangıç | 1. adım (counter) | 2-3. adım (×1,5 + S2) |
|---|---|---|---|
| Draft'ın gerçek ihtimalinin SS'si | 8,4 | 8,6 | **10,9** |
| Sonucun draft'la açıklanan payı | — | %2,9 | %4,7 |
| İki draft'tan iyisi %65+ kazanıyor | — | %14,2 | %23,2 |
| Tek pick: SS / en iyi / en kötü (alt sınır) | 2,8 / +3,3 / −3,2 | 3,0 / +2,5 / −2,6 | **3,7 / +3,6 / −5,0** |
| Bilerek counter pick | — | +3,4 | (koridor aynı) |

Okuma: draft artık belirgin: iki rastgele draft'tan iyisinin ~dörtte biri %65+ kazanıyor (eskiden ~yedide biri), yanlış pick −5 puana kadar acıtıyor. Kalan kenarlar şampiyon verisi meselesi (Alistar, peel'li büyücüler / `fl` 0 ormancılar, Akshan); faz H yöntemiyle, kullanıcı onayıyla.

## Ölçek sonrası kenarlar (2026-12-13, §8.79)

Takım savaşı ölçeğinden (S2) sonra şampiyon başına hata payı ±1,0-1,4. Kesin dışarıda: Alistar %56,4 (alt sınırı %55,2). Sürekli altta: Akshan %44,6 (son dört ölçümde %43,9-46,3). Gürültü sınırında: Seraphine, Lissandra, Orianna, Hwei, Galio, Zilean %55,0-55,7; Viego, Graves %44,9.

| | S2 | **K1 (seçildi)**: Alistar `peel` 2 + Akshan `m` 8 | K2: Alistar `peel` 2 + Akshan `pick` 3 |
|---|---|---|---|
| Alistar / Akshan | %56,4 / %44,6 | %54,0 / %45,9 | %54,1 / %45,2 |
| Bant dışı (Pyke, Draven dahil) | 12 | 9 | 10 |
| Kural farkı 4 / 6 | %59,5 / %64,6 | %59,3 / %64,4 | %59,4 / %64,3 |

K1'de: Mavi %50,6, Engage %54,3, Koruma %51,4, Pick %48,2, erken comp 35'ten önce %28,8. Engage destekler sırada: Alistar %54,0, Thresh %53,4, Nautilus %52,8, Leona %51,8. Bant dışı kalanlar gürültü sınırında: Seraphine %55,8, Lissandra %55,6, Orianna %55,5, Hwei / Galio %55,3, Zilean %55,1, Graves %44,8 (+ Draven %42,1, Pyke %40,1 bilinçli).

## Ormancı eşleşmesi (2026-12-13, §8.80)

K1 orman: orman akışına counter +0,2 / sert +0,4 dk başı (koridorun yarısı), istilada kim girer (+1 / kademe) ve çatışma (+1,5 / kademe). Değerler Claude kararı.

- **Ormanda kademeye göre** (geçici araç, 400 draft × 25 seed × 2): sert counter 14. dk +340-500 altın, ormancı önde %62-68; counter +144-182 altın, önde %56-57 (koridorda sert counter +800-1.200, önde %78-87). Maç oranı satırları sert kademede örnek az (75-175 çift), gürültülü. Orman farkının draft payı %9,7 (koridorlar %12-27).
- **60.000 draft:** K1 orman maçların %19,5'inde, ortalama 194 altın; lehine olan %50,9 ±0,6 kazanıyor (koridor K1 %52,7). Genel tablo aynı: Mavi %50,6, süre 29,9, kural farkı 4 / 6 → %59,4 / %64,4, Engage %54,3, erken comp %46,6 / 35'ten önce %28,9, scale comp kurtarıyor %37,3, 15. dk 3.000-4.999 önde %68,4. Bant dışı sadece gürültü sınırındakiler (Seraphine / Lissandra %55,8, Orianna, Zilean, Hwei, Galio, Zac %55,0-55,3) + Pyke, Draven; Graves banda girdi.
- Okuma: orman counter'ı altına dönüyor ama maça zayıf yansıyor (ormancının altını maçı koridordan az belirliyor, akış yarı ağırlıkta). Güçlendirmek gerekirse düğmeler: `JungleCounterBonus` (koridorla eşit 0,4 / 0,8), gank tarafına kademe; ayrı tur.

## Koridoru kazanan kuleye basar + orman 0,3 / 0,6 + Erken baskı (2026-12-13, §8.81)

Kullanıcı kararları: orman counter'ı biraz güçlensin ama koridordan düşük kalsın; koridoru kazanan kuleye de bassın ("baskılı olup rakibini ezerse kill, kule, minyon: bu sadece erken comp için değil, oyun için böyle"); Erken baskı planının uyumu biraz artsın. Değerler Claude kararı.

- **Teşhis** (5.000 draft, geçici sayaçlar): 14. dk'dan sonra anlatıcı koridorlara maç başı ~95 kez bakıyor; bakışların %60'ında tarafın o koridorda kimsesi yok (düzen, grup, objektif, recall), %14'ünde karşılıklı eşit sayı. Eşitlikte kule hiç yoktu: koridoru ezen CS çalıyor ve kill alıyor (Δ → farm, anlatıcı bütçesi), kuleye dokunamıyordu.
- Kural: savunan karşıdayken (eşit ya da üstün sayı) kişi başı altın farkı eşiği geçen tarafın kule ihtimaline ek, kule katmanıyla azalır (iç ×0,5, inhibitör ×0,35).

60.000 draft (seed 1):

| | Önce (§8.80) | A: 1.000 / 2.000 → %5 / %10 | **B (seçildi): 500 / 1.500 → %10 / %20** |
|---|---|---|---|
| Kuralın kulesi, maç başı | — | 0,07 | 0,30 |
| Maç başı kule | 7,6 | 7,6 | 7,8 |
| Erken comp kazanıyor / 35'ten önce | %46,6 / %28,9 | %46,7 / %29,7 | **%47,5 / %30,3 ✓** |
| Ezilen scale comp kurtarıyor (%25-35) | %37,3 | %36,9 | **%35,1** |
| 15. dk 3.000-4.999 / 5.000+ önde | %68,4 / %79,0 | %68,8 / %79,1 | %69,3 / %80,1 |
| K1 koridor / K1 orman (lehine olan) | %52,7 / %50,9 | %52,6 / %51,2 | %52,8 / %51,3 |
| Mavi / süre / kill | %50,6 / 29,9 / 24,4 | %50,6 / 29,8 / 24,3 | %50,8 / 29,6 / 24,1 |
| Kural farkı 4 / 6, Engage | %59,4 / %64,4, %54,3 | aynı | %59,3 / %64,0, %54,4 |

- Orman 0,2 / 0,4 → 0,3 / 0,6 (A ve B'de): ortalama etki 194 → 291 altın, lehine olan %50,9 → %51,3; koridorun (%52,8) altında, istendiği gibi.
- **Erken baskı** (`--plans`, 60.000 draft): koridor kazancı 0,15 → 0,25, 14 → 15. dk. Bütün planlara karşı %49,5 → %51,0; Dengeli'ye karşı uyan / nötr / uymayan %51,1 / %51,0 / %47,0 → %52,3 / %52,7 / %48,3 (örnekler ~1.300 maç, ±2,7: uyan ile nötr arası gürültü). Diğer planlar aynı.
- **Açık (ayrı iş): Split %54,6-55,2 baskın** (hedef %47-53; matriste Ejder & late'e karşı %60, uymayan Split %57,9). Kule kuralı sebep değil: kural kapalıyken (ek ihtimaller 0) Split %55,2. Son plan ölçümü (§8.65, %50,9) ile bugün arasındaki turlardan biri (konumlu simülasyon, counter, ×1,5) yükseltti; teşhis sonra.

## Ejder yığını + ruh 3 (2026-12-13, §8.82)

Kullanıcı: ejderler ve ruh güçlensin, gerçek oyundaki gibi yığılsın. Her ejder takım savaşlarında d +0,5 (maç boyu, Elder hariç), ruh 2 → 3.

- **Sebep:** ejder 200 takım altını + ruh sayacıydı, takas edenin kulesi 450 altın. Ejder kararında takas başa başta bile iyiydi.
- Ölçüm: 10.000 draft (kullanıcı: 60.000 çok uzun; 6 koşu paralel ~5 dk), seed 1, aynı seed'le önce (§8.81) → sonra. Hata payı genel satırlarda ±0,7-1,3, karar hücrelerinde ±1,0, planlarda ±1,3.

| | Önce (§8.81) | Sonra |
|---|---|---|
| Ejder kararı önde: savaş / takas | %64,5 / %66,7 | %66,7 / %67,0 |
| Ejder kararı başa baş: savaş / takas | %49,0 / %51,0 | **%50,5 / %49,5** |
| Ejder kararı geride: savaş / takas | %32,9 / %35,8 | %32,6 / %33,7 ✓ (geride olan için takas hâlâ biraz iyi) |
| Ruh alınan maç / ruhu alan kazanıyor | %47,6 / %66,4 | %48,9 / **%70,7** ✓ |
| 15. dk 3.000-4.999 / 5.000+ önde | %69,8 / %80,3 | %71,8 ✓ / %82,6 (hedef %70-80, hafif üstünde) |
| Mavi / süre / kill / kule | %50,4 / 29,6 / 24,1 / 7,8 | %50,4 / 29,4 / 24,0 / 7,7 |
| Erken comp / 35'ten önce, ezilen scale comp | %47,4 / %29,2, %33,6 | %49,1 / %31,3 ✓, %30,9 ✓ |
| Engage / Split (kimlik) | %54,7 / %47,0 | %55,0 / %46,7 |
| Kural farkı 4 / 6 | %58,9 / %64,6 | %60,0 / %65,6 |

- **Planlar** (`--plans`, 10.000 draft): Split %55,1 → **%52,2 ✓** (bandın içinde). Split'in varsayılan ejder kararı takas: ejder değerlenince takas pahalılaştı. Matriste Split vs Ejder & late %62,0 → %57,8 (hâlâ yüksek), Dengeli'ye karşı uymayan Split %64,6 → %60,4 (uyum ters: örnek 144 maç, ±4). Diğerleri: Dengeli %48,4 · Ejder & late %49,4 → %50,5 · Erken baskı %51,4 → %52,2 · Bot baskısı %48,7 → %49,5 · Hızlı bitir %49,2 → %49,3 · İstila %47,9 → %48,0.
- Okuma: §8.81'deki "Split baskın" sorununun büyük kısmı ejder takasının fazla değerli olmasıymış; ejderin değeri arttı, Split'in sabit takası artık bedelli. Kalan: Split vs Ejder & late ve uymayan Split (ayrı tur).

## Split teşhisi (2026-12-14)

§8.82'den sonra kalan: Split vs Ejder & late %57,8, Dengeli'ye karşı uymayan Split %60,4. Split planının parçaları tek tek kapatıldı (`--plans`, 10.000 draft, seed 1, geçici kopyalar):

| Deney | Split genel | Split vs Ejder & late | Uymayan Split (144 maç, ±8) |
|---|---|---|---|
| Şimdiki hâl | %52,2 | %57,8 | %60,4 |
| Ejder varsayılanı savaş (takas değil) | %50,4 | **%50,1** | %58,3 |
| Düzen eğilimi yok (`SplitLayoutTilt` 0) | %51,7 | %57,0 | %58,3 |
| Split düğmeleri kapalı (`SplitAnyTag`, `AnswerChanceCut`, `DuelBonus`) | %52,3 | %58,0 | %60,4 |

- Ejder & late'e karşı üstünlüğün tamamı sabit ejder takasından: Ejder & late'in gücü ejder savaşında (+4,5); Split savaşmayınca boşa gider, Split o sırada yan koridorda kule alır.
- Split'in kendi düğmeleri ölçülebilir bir şey yapmıyor (kapalıyken aynı).
- Uymayan Split satırı 10.000 draft'ta gürültü içinde (144 maç).
- **Karar (kullanıcı): kabul.** Split bantta (%52,2, baskın değil); Ejder & late'e karşı %58 plan eşleşmesi, "üstün eşleşme %55-60" bandında: ejderi bırakıp haritayı alan, ejdere oynayanı yener. Açık (isteğe bağlı): Split düğmelerinin etkisizliği, plan uyumunun zayıflığıyla birlikte.

## Locke, Zaahen, Yunara (2026-12-14, §8.83)

Kitler internetten (Claude), taslak geçici 173'lük havuzda. Ölçüm: 6 seed × 10.000 draft paralel (60.000'e denk, şampiyon başına ±1,0-1,4; kullanıcı: tek 60.000 çok uzun).

| Şampiyon | e-m-l, econ | Etiketler | Taslak | Son |
|---|---|---|---|---|
| Zaahen (top, dövüşçü) | 7-8-6, 1 | fl 2, en 1, pick 1, dive 1, split 2, mob 2, aoe 1 | %58,3 (en 2, dive 2, l 7; havuzun en güçlüsü) → %54,1 (en 1, dive 1) | **%52,4** (l 6) |
| Locke (mid, suikastçı, AP) | 7-8-6, 2 | poke 1, pick 2, dive 2, mob 3, aoe 1 | %50,5 | **%50,5** |
| Yunara (adc, nişancı, AP 0,3) | 4-7-8, 3 | poke 1, mob 1, aoe 1 | %48,8 / %47,3 (l 9, hiper taşıyıcı; Zaahen'in ilk taslağıyla / düzeltmeleriyle) | **%46,0** (kullanıcı: l 8; bandın alt sınırı) |

- Genel tablo yerinde: Mavi %50,2-50,6, süre 29,3-29,5. Bant dışında eskiler: üstte Orianna %56,4, Azir / Ashe %55,9 / %55,8, Zac %55,7, Vi %55,4 (gürültü sınırı); altta Vladimir, Graves, Blitzcrank ~%44, bilinçli Draven %41,3, Pyke %40,6.
- Yunara bandın alt sınırında: düğme geç 8 → 9 (hiper taşıyıcı, ~%47-49) ya da `aoe` 1 → 2 (Jinx gibi); kullanıcı isterse.
