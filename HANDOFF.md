# HANDOFF — Muavin Sim

Tarih: 2026-09-28 · Son commit: `a1c9147` (main)

Unity 6 (6000.6.0f1), URP, Netcode for GameObjects ve yeni Input System kullanılıyor.

## Çalışma kuralları

- Kod değişikliğinden sonra `graphify update .` çalıştır (CLAUDE.md).
- Commit yalnızca kullanıcı "commit and push" dediğinde yapılır.
  - Commit'ler `main` dalına gider.
  - Commit mesajının sonuna `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>` eklenir.
- Commit'e girmeyecek dosyalar:
  - `Assets/_Recovery/` ve `Assets/_Recovery.meta`
  - `Assets/Scripts/Vehicles/VehicleWheelTuning.cs(.meta)`
  - `Assets/Data/VehicleWheelTuning.asset(.meta)`
- Sahne kodla kurulur. Elle düzenlenmez; menüden yeniden üretilir: `Tools > Set Up Multiplayer Foundation` (`PlayerSceneSetup.SetupPlayer`).
- Unity kapalıysa sahne batch modda kurulabilir. Açık olup olmadığını `tasklist | grep -ci unity.exe` ile kontrol et.
  ```
  "/c/Program Files/Unity/Hub/Editor/6000.6.0f1/Editor/Unity.exe" -batchmode -nographics -quit \
    -projectPath "$(pwd -W)" -executeMethod PlayerSceneSetup.SetupPlayer -logFile <log>
  ```
  Unity açıksa kullanıcıdan menüyü çalıştırmasını iste.
- Batch testleri için geçici `Assets/Editor/TempBusProbe.cs` yazılır. İş bitince `.meta` dosyasıyla birlikte silinir.

## Alınan kararlar

### Sahne ve ağ

- Bütün sahne editör script'iyle kurulur. NetworkObject'ler sahnede önceden hazır durur; runtime'da spawn yapılmaz.
- Private serialized alanlar reflection ile atanır.
- RPC isimleri `...Rpc` ile biter.
- Senkron zaman aşımları `NetworkManager.ServerTime.Time` ile tutulur.

### Otobüs modeli ve collider'lar

- Model: `Bus_Big.glb` (2026-09-28'de yenisiyle değiştirildi). Gerçek boyutta (13.3 × 2.5 × 3.8 m), yani ölçek 1.
  - Parçalar `Bus_Coach_HD` altında. Model uzunluğu Z'de, ön -Z'de, kapılar sağda.
  - Oyunun geri kalanı otobüsü "ön local -X, genişlik Z" olarak okuyor. Bu yüzden `SetupBusModel` parçaları düz bir `Bus` köküne 90° Y döndürerek taşıyor: ön -X, kapı tarafı +Z. Runtime kodu değişmedi.
- Parçalar isimle bulunuyor:
  - `Bus_Body`, `Int_Floors`, `Seat_Driver`, `Int_Galley`.
  - `Door_*` kapı kanatları. Yolcu kapısı `Door_Middle`, şoför `Trigger_FrontDoor` işaretinin dışından iner.
  - Tekerlekler `Wheel_Front/Drive/Tag_L/R`. Önler döner.
- Koltuklar isimdeki numaralardan gelir: `Seat_07`, `Seat_02-03`, `Seat_28-32_RearBench`. Blok içinde soldan sağa numaralanır; 32 koltuk var, 2+1 düzeni. Kalça noktası minder üstünde (mesh'ten ölçülür).
- Collider'lar:
  - Kapı açıklıklı duvarlar.
  - `Int_Floors`'un yukarı bakan her yüzüne bir slab. Basamaklar ≤ 26 cm; CC doğrudan çıkıyor, rampa yok.
  - Tekerlek merkezi yüksekliğinde taban plakası; en alt basamakların altı açık.
  - Koltuk blokları, `Seat_Driver`/`Seat_Muavin` kutuları, `Int_Dashboard`/`Int_Partitions` için parça başına kutu.
  - `Int_LuggageBays`, `WheelWells`, `Rail_*` ve genel "içerideki her şey" döngüsü bilerek dışarıda; AABB'leri merdiveni kapatır.
- Çay, su, kolonya, kek, meyve suyu ve soda `Int_Galley` tezgâhında önden arkaya yan yana: görünmez collider bölümleri, eşyalar tezgâh üstünde. Modeller `Models/equipments`; eldeki modeller `Resources/DrinkProps`. Sadece çay dökülür (su kapalı şişede).
- Malzemeler: modelin kendi malzemeleri `Assets/Materials/Bus/<isim>.mat` olarak URP Lit kopyalanır. Bir kez oluşturulur, sonraki düzenlemeler korunur. Cam saydam.
- Kök BoxCollider kapalıdır; sadece `hullExtents` için tutulur (atalet hesabı ve RoadGenerator).
- Oyuncu `cabinVolume` içindeyken otobüse parent olur. Otobüsün içinde FPS kamera zorunludur.

### Sürüş

- Araç raycast tekerleklidir.
- Şanzıman 12 vitesli AMT'dir:
  - Overdrive oranlar (12. vites 0.84), final oran 3.0. Tork tepe 1320 Nm (2026-10-01'de kullanıcı isteğiyle ~%20 artırıldı, önce 1100), 1900 rpm'de 1270. Otomatik vites 1350–1900 rpm'de büyütür.
  - Kalkış debriyajı 1100 rpm'de.
  - Turbo gecikmesi var.
  - Otomatik mod 3. vitesten (7.75) başlar ve başlangıç vitesinin altına inmez; bu, kalkışta kickdown'ı önler.
- Direnç: CdA 3.1 (aerodinamik modern otobüs; 4.8 ile ~130 km/h'yi geçemiyordu), rolling 0.008.
- Azami hız 41.7 m/s (150 km/h). Boşken ~90 sn, dolu ~135 sn'de ulaşılır (simülasyonla hesaplandı).
- Hız sabitleyici: C (sürücü makinesinde; S, el freni, kapı veya geri vites kapatır).
- Kapı açıkken interlock devrededir: gaz 0'lanır, kapı freni uygulanır.

### Oynanış kuralları (TripManager)

- Hız sınırı 100 km/h. Sürüş ayaklarında 500–900 m'de bir radar çıkar (300 m ileride, kapı tarafında). +5 km/h toleransın üstü ceza: 300 TL + km/h başına 20 TL.
- Yolcular sınırın 10 km/h üstünde memnuniyet kaybeder ve arada bir şikâyet eder.
- Varış saati otogardan çıkışta belirlenir: iki ayak 70 km/h ortalamayla + mola + 90 sn. Zamanında varış +300 TL, geç varış dakika başına -100 TL.
- Duraklarda uzaktan görünen ışık sütunu var. H tuşu kontroller kartını açar (`ControlsHelp`).
- Yük kütlesi yolcu başına 75 kg, bagaj başına 15 kg'dır. Her 0.5 saniyede kütle, atalet ve süspansiyon güncellenir.

### Ses

- Motor rölantisi ve turbo ıslığı gerçek kayıttan: `Assets/Sounds/Neoplan V8 Mercedes OM 442 LA Sound.mp3`.
  - Kayıtta konuşma var: yaklaşık 3.2–5.3, 12–13.4, 21.3–26, 31.5–32.3, 44.8–46.3 sn ve 51.2 sn sonrası. Bu bölgeler kullanılmaz.
  - `Resources/Audio/EngineIdle_V8.wav`: 35–39 sn aralığındaki bas ağırlıklı rölantiden (~670 rpm) seamless loop.
  - `Resources/Audio/TurboWhistle.wav`: 16–21 sn aralığındaki gaz sonrası ıslıktan (~1.7–2.5 kHz); sabit 2.8 kHz'e taşındı.
  - Kayıttan gelen rölanti 950–1500 rpm arasında prosedürel loop'a crossfade olur. Prosedürel loop da artık V8.
  - Kullanıcı isteği: kalın, derinden gelen ses; tizler maskeli. Rölanti WAV'ı +7 dB bas (<180 Hz), 1.8 kHz üstü yumuşak raf filtresiyle ~-10 dB. Oyunda Q 0.7'lik low-pass gazla 900 Hz'den 3.2 kHz'e açılır. Turbo 2.6 kHz low-pass arkasında ve daha kısık; `recordedIdleRpm` 720 (kayıt biraz daha pes çalar).
- Diğer sesler prosedürel ve seamless loop'tur:
  - Tonlar tam Hz katlarından oluşur.
  - Gürültü dairesel filtreden geçer.
  - Darbeler loop sınırında sarar.
- Ayar referansı: `Assets/Sounds/Military Diesel Truck Turbo Whistle.mp3`. Kullanıcı isteğiyle bundan daha kalın (bas ağırlıklı motor ve egzoz) ve turbo daha sessiz, temiz bir ıslık.
- Kapı ve vites tıslaması için `ProceduralAudio.AirHiss` kullanılır.

### İnsan figürleri

- Boy 1.75, figür ölçeği 0.85, kalça yüksekliği 0.85.
- NPC'lerin eni 0.6 ölçekte; koltuğa sığmaları için.
- Oyuncunun CharacterController ayarları:
  - Yarıçap 0.22.
  - Step 0.45, slope 60.
  - Kamera y = 1.5.

### İçecekler

- Bardak ve kettle modelleri `ModelFit` ile ölçeklenir.
- `Resources/DrinkProps` asset'i sahne kurulurken oluşturulur. Bu sayede sahneye bağlamadan yüklenebilir.

### Core loop (2026-09-29, batch play-mode testiyle doğrulandı)

- Seferler ardışık: her sefer bir öncekinin vardığı otogardan başlar. İlk sefer host başlayınca `TripManager` tarafından açılır.
- Havuzlar: 12 yolcu (`NpcFollower`/`Passenger`, gizli bekler) ve 45 bagaj (`BaggagePickup`, her boy × renk 5 adet). Her sefer bunlardan seçer, bilet ve bagaj kodlarını çalışma anında üretir. Yolcu sayısı: 2 + host seviyesi (3–12).
- Akış: otogarda bagajları otobüsün bagaj bölmesine yükle (sol tık) → yolcu biner → yol, mola → varışta bagajı bölmeden çıkar (R), sahibine ver (E) → rapor → host "Sonraki sefer".
- Bagaj bölmeleri: modeldeki `BayVolume_A/B`. Yerleştirilmiş bagaj ağ üzerinde park edilir (yeraltı, donuk); her peer bölmede yerel bir kopya (`StowedBag`) gösterir. Bölme ızgarası yer durumu bu replike durumdan kurulur.
- Kariyer: `CareerProgress` (PlayerPrefs; para, XP, seviye). Her seviye 1 yetenek puanı verir. `Skills` gerçek etkiler taşır (id'ler `srv_*`, `bag_*`, `road_*`). Sunucu kurallarında host'un yetenekleri geçerlidir.
- Test yöntemi: geçici bir editör script'i play mode'a girip host başlatır, seferi kodla oynatır (`EditorApplication.EnterPlaymode`). Projede Enter Play Mode Options açık (domain reload yok), bu yüzden hook `Run` içinde de kaydedilmeli.

### Durak ve yanaşma (2026-09-29, batch testiyle doğrulandı)

- Durak modeli: `Assets/Models/stops/BusStop.glb`. Sahne kurulumu bunu `Assets/Prefabs/BusStop.prefab`'a çevirir: malzemeler `Assets/Materials/Stop`'a gider, katı parçalara BoxCollider eklenir. Model yoksa placeholder şekiller kullanılır.
- Yanaşma otobüs merkezine göre değil, ön kapıya göre yapılır. `BusInterior.FrontDoorWorld` modelden ölçülür: merkezin 5.71 m önü, 1.28 m sağı, yer seviyesi. Bu nokta durağın `Point_BusDoor`'u ile hizalanır.
  - Otogarda durak, `Point_BusDoor` ön kapıya denk gelecek şekilde konur.
  - Yoldaki duraklar ön kapı hattının 250 m ilerisine ve 2.5 m sağına konur.
- Varış şartı: ön kapı ile işaret arası yol boyunca ≤ 2 m, yanal ≤ 1.5 m; otobüs durmuş ve kapılar açık. Değilse ipucu anonsu yapılır, HUD mesafeyi gösterir. Yolda sarı bir çizgi kapı noktasını işaretler.
- Yolcular otogarda `Point_Waiting_*` noktalarında bekler; tabela yazısı `Point_SignText`'e gelir.
- Yolcular hâlâ orta kapıdan biner. Orta kapı, ön kapının 6.35 m gerisinde, peronun ucunda kalır.

### Rigged insan figürü (2026-10-01, model geldi, batch kurulum + probe ile doğrulandı, oyunda test edilmedi)

- HumanRigged.glb glTFast ile içe aktarılır (`animationMethod: 2`, Mecanim/Generic). Humanoid avatar yok; kemik adları Mecanim standardında değil, Generic kalmalı. Probe: Sit'te kalça 0.85 m, CrouchIdle'da 0.55 m.
- Şoför: sürerken `PlayerController.UpdateFigurePose` figürü (visualBody) 0.85 m aşağı alır ve oturtur (her peer'de, `Vehicle.DriverClientId`). Kamera oyuncu kökünde kaldığı için bakış açısı değişmez.

- `Assets/Models/people/HumanRigged.glb` varsa `BuildHumanoid` onu kurar (`BuildRiggedHuman`); yoksa eski parçalı Human.glb ve `HumanoidLimbAnimator` kullanılır.
- Model: tek iskelet ve skinned mesh'ler. Varyant obje adları ve materyal adları Human.glb ile aynıdır, bu yüzden `HumanAppearance` değişmeden çalışır.
- Klipler (glTFast Mecanim, hepsi loop): Idle, Walk, Run, TurnLeft, TurnRight, Jump, Fall, CrouchIdle, CrouchWalk, Sit, Carry. `Armature|Idle` gibi önekler atılır. Eksik klip uyarı olarak loglanır.
- `HumanAnimator` klipleri Playables mixer'la, Animator controller olmadan oynatır.
  - Hız, dikey hız ve dönüş, figürün bulunduğu parent uzayında ölçülür (otobüste ayakta durmak yürüme sayılmaz).
  - Yürüme ve koşma hızla harmanlanır, klip hızı yer hızına göre ayarlanır.
  - Jump tek sefer oynar, son karede durur.
  - Carry, sadece kollarda bir üst katmandır (AvatarMask: adında Shoulder, Arm veya Hand geçen kemikler).
- Oyuncu: eğilmede figür ölçeklenmez, CrouchIdle/CrouchWalk oynar. Elde bir şey varsa Carry, direksiyondaysa Sit (`Vehicle.DriverClientId`).
- Yolcu: oturma `Passenger.ApplySeated` üzerinden gelir.
- Sit klibinde Hips kemiği 0.85 m'de kalır: koltuğa yerleştirme `seat - up * 0.85` ile yapılır.

### İnsan figürü (2026-09-29, batch testiyle doğrulandı)

- Model: `Assets/Models/people/Human.glb`. Parçalı yapıda: armature yok, parçalar pivot Empty'lerine bağlı.
  - Boy 1.75 m, kalça pivotu 0.85 m (`Passenger.HipHeight`), diz 0.47 m, genişlik 0.46 m.
  - Ölçek 1; model koltuğa zaten sığdığı için daraltma yok. Malzemeler `Assets/Materials/People`'a kopyalanır.
- `PlayerSceneSetup.BuildHumanoid` hem oyuncu hem NPC figürünü kurar. Model yoksa eski kapsül figür kullanılır.
- `HumanoidLimbAnimator`:
  - Yürürken arkadaki bacağın dizi bükülür.
  - Otururken kalça -90°, diz +90°, kollar 25° öne. Bacak kısaltma artık sadece dizsiz figürde var.
- `HumanAppearance.Apply(seed, conductor)`: varyant parçaları açıp kapatır, ten, saç ve giysi renklerini MaterialPropertyBlock ile boyar.
  - Çift seed kadın, tek seed erkek görünüş verir.
  - Yolcu seed'i `Passenger.appearanceSeed` NetworkVariable'ında tutulur, her sefer yenilenir. İsim, görünüşe uygun listeden seçilir.
  - Muavin: yelek ve kravat, seed `OwnerClientId`'den türetilir.
- NPC'ler engele takılınca (0.6 sn'de 0.25 m'den az ilerleme) 0.8 sn yana adım atar (`NpcFollower.AvoidObstacles`). Duraktaki saksılar yürüme yolunu kesiyordu.
- Oturuşta ayaklar zeminden 0.18 m yukarıda kalıyor: koltuk minderi zeminden 0.61 m yüksek, baldır 0.47 m.

### İkram deposu ve tezgâh stoğu (2026-10-01, batch kurulum + probe ile doğrulandı, oyunda test edilmedi)

- `RefreshmentStock` iki katmanlıdır.
  - Tezgâh: her türden 3 adet (`counterCapacity`). `CounterShelf` "Items" altındaki ilk N objeyi gösterir: 3 su, birini alınca 2.
  - Depo: çay 10, su 8, kolonya 12, kek 6, meyve suyu 6, soda 6.
- Depo dolabı (`RefreshmentDepot`): orta kapıdan girerken solda, basamak boşluğunun arka duvarında, galley'nin altında.
  - Ağız bus local (1.13, 0.70, 0.65), -X'e (basamaklara) bakar. Boyut 0.60 × 0.80 × 0.64; tepesi galley zemin plakasının (y 1.53) altında kalır.
  - Probe: 3. basamaktan ağzın 0.85–1.30 m'si hedeflenebilir.
- Akış:
  1. Depoda E, elde `DrinkType.CounterRefill` ("İkram kasası") verir.
  2. Tezgâhta E: her tür tezgâh kapasitesine kadar depodan doldurulur.
  3. Marketten alınan koli (`Supplies`) depoda E ile depoyu doldurur; maliyet `supplyCosts`'a yazılır.
- Modeller geldi ve bağlandı (batch probe; yoksa placeholder kullanılır):
  - `Assets/Models/equipments/RefreshmentDepot.glb`: ağız Blender -Y, orijin ağzın alt ortası. Varsa `Point_SignText`'e "İKRAM DEPOSU" yazılır.
  - `Assets/Models/equipments/DepotCrate.glb`: elde gerçek boyutunda tutulur (0.164 m).

### Mola tesisi marketi ve ikram stoğu (2026-10-01, derlendi + batch kurulum/probe, oyunda test edilmedi)

- `RefreshmentStock` (Bus üzerinde, `NetworkList<byte>`) her ikramın stoğunu tutar: çay 10, su 8, kolonya 12, kek 6, meyve suyu 6, soda 6.
  - İlk seferde dolu başlar, seferler arası stok kalır.
  - Tezgâhtan her alış 1 düşer. Biten ikram alınamaz. 2 kalınca ve bitince herkese uyarı gider.
- Mola tesisinde `MarketStand` bulunur. `TripManager.BuildMarketStand`, rest stop görseliyle birlikte kurar.
  - Konum: stop space (2.7, 0.18, 14.2), kapıyla çay bahçesi arası. Probe ile çakışma yok.
  - Kökü TripManager'ın altına bağlıdır, çünkü Interactable bir NetworkObject ister.
- Akış:
  - E ile marketten `DrinkType.Supplies` ("ikram kolisi") alınır. Elde taşınır, yolcuya verilemez (`IsServable`).
  - (Güncel: koli artık depoya boşaltılır, bkz. İkram deposu.) Tezgâhta E: tüm stok dolar. Eklenen birim × fiyat (çay 4, su 6, kolonya 2, kek 12, meyve suyu 10, soda 10 TL), raporda "İkram alımı" satırına gider (`supplyCosts`).
- Molaya varınca stok %70'in altındaysa hatırlatma yapılır.
- Modeller geldi ve bağlandı (batch probe ile doğrulandı; yoksa placeholder kullanılır):
  - `Assets/Models/stops/MarketStand.glb`: müşteri tarafı Blender +Y. Varsa `Point_SignText`'e "MARKET" yazılır.
  - `Assets/Models/equipments/SupplyCrate.glb`: elde 0.22 m yüksekliğe ölçeklenir.

### Takograf (2026-10-01, derlendi + batch kurulum/probe, oyunda test edilmedi)

- `Tachograph` (Bus üzerinde, NetworkBehaviour, sunucu hesaplar) AB/AETR kurallarını uygular, hızlandırılmış saatle: `gameHourSeconds` = 80 sn, 1 takograf saati.
  - Kesintisiz sürüş en fazla 4.5 sa. Ardından 45 dk mola; 15 + 30 dk olarak bölünebilir (bu sırayla).
  - Günlük sürüş en fazla 9 sa. Her yeni sefer (`StartTrip`) günlük dinlenme sayılır: `ServerNewDay`.
- Modlar:
  - Sürüş: otobüs hareket ediyor.
  - Mola: duruyor ve şoför koltuğu boş (motor kapalı).
  - Diğer iş: duruyor ama şoför koltukta. Sürüşe eklenmez, mola da sayılmaz.
- Sınır aşımı "cezalanmamış dakika" olarak birikir. 5 dk'yı geçince `HasViolation` olur ve polis çevirmesi kurulur. Polis her kontrolde takografı okur (`ServerFine`):
  - Kesintisiz aşım: 400 TL + her başlayan yarım saat için 100 TL.
  - Günlük aşım: 600 TL + her başlayan yarım saat için 100 TL.
  - Çevirmeden kaçarsan 2 katı.
- Raporda `tachoViolations` ve `tachoFines` görünür. Şoför HUD'unda takograf satırı var.
- Panel cihazı: direksiyonun 0.7 m sağında, orta konsolun üstünde (panel BoxCollider'larından hesaplanır; üst üste binenlerde en yüksek yüzey), şoföre dönük. `Assets/Models/equipments/Tachograph.glb` varsa o kullanılır, `Point_Display`'e ekran yazısı gelir. Yoksa siyah kutu.

### Radar ve polis çevirmesi (2026-10-01, derlendi, oyunda test edilmedi)

- Kullanıcı isteği: radar cezayı doğrudan kesmez. İhlal `pendingFine` olarak tutulur.
- Radardan 200 m sonra, bir sonraki durağa önce yer varsa sağ bankete bir polis çevirmesi kurulur: 500 m ileride, araç yol kenarından 1.5 m dışarıda. Yer yoksa sonraki etapta kurulur; sefer biterse ceza düşer.
- Ön kapı `Point_BusStop`'a ±8 m (yol boyu) / 3 m (yan) yakınken 4 sn durursan ceza yazılır.
- Durmadan 30 m geçersen ceza 2 katına çıkar, üstüne 500 TL kaçma cezası eklenir. Raporda `policeEvasions` görünür.
- Çevirme varken yeni radar kurulmaz.
- Model: `Assets/Models/environment/PoliceCheckpoint.glb` (kurulum atar, batch probe ile doğrulandı). Yoksa placeholder kullanılır. Işıklar glTFast `emissiveFactor` ile yanıp söner; levha yazısı `Point_SignText`.
  - Eksenler (Unity): +Z trafik yönü, +X yoldan dışarı, orijin polis aracı.
  - Blender karşılığı: trafik -Y yönüne akar, yol +X tarafında.
  - `Light_*` malzemeleri yanıp söner.

### Dış kapaklar ve motor arızası (2026-10-02, batch play-mode testiyle doğrulandı; otobüs modeli revizyonu bekleniyor)

- Bagaj kapakları artık yolcu kapılarıyla (F) açılmaz. `BusInterior.bayDoors` boş bırakılır.
- `BusHatches` (Bus üzerinde): `BayDoor_*` ve `EngineHatch` kapaklarını `openMask` (ushort) ile ayrı ayrı tutar.
  - Plug hareketi: 5 cm dışarı, sonra yüksekliğin %95'i kadar yukarı, 1.1 sn. Dışarı yönü yan kapaklarda yerel ±Z, arka kapakta +X.
  - Her kapağın üstünde kapakla birlikte hareket eden `HatchTrigger` (`BusHatch`, E) var.
  - Eşleşme: L1/R1 → bölme 0, L2/R2 → bölme 1, L3/R3 → "Servis" (bölme yok).
- Bagaj yerleştirme ve çıkarma (R) sadece o bölmenin kapağı açıkken yapılır. Kapalıysa "Bagaj kapağı kapalı" ipucu çıkar.
- `BusEngine`:
  - Aşınma: 120 km'de %100; 1900 rpm üstü ve ağır yük aşınmayı artırır.
  - Arıza ihtimali km başına yeni motorda 0.0005, tamamen aşınmışta 0.12.
  - Arızalar: LowPower (gaz ×0.45, 45 km/h sınır) ve Stalled (drivetrain çalışmaz, `EngineRunning` false).
  - Onarım: `EngineAccess` trigger'ı sadece motor kapağı açıkken aktif olur; otobüs durmalı.
    - Arıza onarımı 20 sn; ücret LowPower 300 TL, Stalled 500 TL.
    - Arıza yokken bakım 12 sn, 350 TL; motor %100'e döner.
  - Raporda `repairCosts` görünür. HUD'da motor ışığı ve TripHud satırı var.
- Model revize edildi (`Bus_Big.glb`): arka alt kısımda `Engine_Bay` bölmesi ve motor parçaları var (`Engine_Block`, `Engine_Turbo`, `Engine_Radiator`, `Engine_Belts` vb.). Hepsi `Bus_Coach_HD` altında; kapak `EngineHatch`. `EngineAccess` kutusu, `Engine_Bay` hariç `Engine_*` parçalarını kapsar. Model yoksa arka alta geçici panel konur. Batch probe ile doğrulandı: kapak 5,7 cm dışarı ve 1,12 m yukarı kayıyor, açıkken nişan `EngineAccess`'e geliyor, motor işi başlıyor, bagaj kapakları çalışıyor.

### Hatlar ve ilerleme, büyük otogar (2026-10-02, batch play-mode ile doğrulandı; BusTerminal.glb bağlandı)

- Her sefer `TripManager.lines`'tan bir hattı işler ve hep Ankara otogarından (rota başı, `RoadGenerator.StartDistance`) başlar. Seferler arası "gün" geçer.
  - Otobüs başa taşınır: `ServerResetUnderBus(toStart)`. Otobüsü bir istemci sürüyorsa `PlaceBusOwnerRpc` ile taşınır.
  - Dışarıdaki oyuncular `PlayerController.TeleportOwnerRpc` ile taşınır.
  - Boarding, otobüs başa varınca (`startPending`, en fazla 3 sn) `BeginBoarding` ile kurulur.
- Hatlar (rota mesafesi, mola, bilet, açılış seviyesi):

  | Hat | Mesafe | Mola | Bilet | Seviye |
  |---|---|---|---|---|
  | Mamak | 8 km | yok | 250 TL | 1 |
  | Hasanoğlan | 30 km | 16.5 km | 400 TL | 2 |
  | Elmadağ | 38 km | 20 km | 500 TL | 4 |
  | Kırıkkale | 73.5 km | 40 km | 800 TL | 6 |

  - Molasız hatta kalkışta doğrudan ToDestination'a geçilir.
  - Kilit, host'un `CareerProgress.Level`'ına göredir.
- Rapor ekranı: host hat butonuyla açık hatlar arasında geçer, `RequestNextTrip(line)` ile seçer. Raporda kilitli hatlar açılış seviyeleriyle listelenir.
- Büyük otogar: `Assets/Models/stops/BusTerminal.glb` → `Assets/Prefabs/BusTerminal.prefab`.
  - Katı parçalar: Ground, Platform, Building, Column, ParkedBus, Kiosk, Wall. Building, Wall ve Platform parça parça kutulanır.
  - Terminal ve Destination durakları bunu kullanır; yoksa otobüs durağı kullanılır.
  - İşaretler: `Point_BusDoor`, `Point_SignText` (büyük yazı, 0.14), `Point_Waiting_*`, `Point_TireShop`.
- Durak görselinin kapladığı alandaki rota binaları gizlenir: `RouteBuildings.ClearArea`.
- Probe sonucu:
  - Otogar 160 × 90 m, 26 bin üçgen, 209 collider.
  - Kapı işareti otobüsün ön kapısına 1 cm.
  - Yolcular ön peronda bekliyor.
  - Tamirhane `Point_TireShop`'ta (terminal space -62, 0, 14).
  - Altında kalan 14 bina gizleniyor.

### Lastikler (2026-10-02, batch play-mode testiyle doğrulandı; 3 model bağlandı)

- `TireSystem` (Bus üzerinde, sunucu hesaplar):
  - Her tekerlek kullanıldıkça aşınır: 40 km'de %100, hız ve yükle artar.
  - Km başına patlama ihtimali yeni lastikte 0.0008, tamamen aşınmışta 0.3'tür (aşınmanın küpüyle büyür). 80 km/h'de ×1, hızın karesiyle artar.
  - Aşınma, `NetworkList<byte>` ile yüzde olarak paylaşılır; patlaklar `flats` bit maskesiyle.
- Patlak lastik (`VehicleWheel.IsFlat`, değeri `Vehicle` her adımda aktarır):
  - Yuvarlanma yarıçapı ×0.75, tutuş ×0.45, 2.5 m/s² sürüklenme (o tarafa çeker).
  - `Vehicle.TopSpeed` 25 km/h'ye düşer.
  - Patlama sesi ve tekerlek turuna göre çalan "lap lap" sesi prosedüreldir.
- Yol yardımı:
  1. Otobüsteki biri L'ye basar.
  2. 60 sn sonra lastikçi gelir; otobüs duruyorsa servis aracı arkasına park eder (yoksa "durdur" uyarısı verir).
  3. Tamirci patlak tekerleğin yanına geçer; otobüs dururken 25 sn çalışır, hareket edince iş durur.
  4. Ücret: 400 TL + lastik başına 200 TL.
- Otogar tamirhanesi (`TireShop`): Terminal ve Destination duraklarında `BuildTireShop` ile kurulur.
  - Konum: platformun ötesinde, otobüsün önünde. Altında rota zemini olan ilk aday nokta seçilir; altına her durumda beton plaka konur, çünkü şehirde zemin boşlukları var.
  - Yalnızca %25'ten fazla aşınmış ve patlak lastikleri değiştirir: lastik başına 120 TL.
- Raporda `tireCosts` görünür. TripHud'da patlak ve servis satırı, şoför HUD'unda aşınma göstergesi var.
- Not: `TripManager.Ground` zemin bulamazsa artık sorulan noktanın yüksekliğini döndürür (önceden y = 0 döndürüyordu).
- Modeller (yoksa placeholder kullanılır):
  - `Assets/Models/stops/TireShop.glb`: tabela yazısı, `Sign_Yellow` parçasının önüne yazılır.
  - `Assets/Models/vehicles/ServiceVan.glb`
  - `Assets/Models/people/TireMechanic.glb`

### Trafik (2026-10-02, batch play-mode testiyle doğrulandı; 10 araç modeli bağlandı)

- `TrafficManager` sahnedeki "Traffic" NetworkObject'idir. Sunucu sürer; `NetworkList<Car>` (model, renk, yön, rota mesafesi, yanal, hız) 5 Hz ile gönderilir, her peer arada kendisi ilerletir.
- Şeritler (bizim yolun merkezine göre): bizim yön +3 (yavaş) / -3 (hızlı); karşı yön -17 (hızlı) / -23 (yavaş).
- Otobüsün çevresinde 24 araç bulunur: önde 1.5 km, arkada 0.7 km.
  - Otobüse 400 m'den ve dünyada 150 m'den yakın doğmaz.
  - Karşıdan gelenler otobüsü 300 m geçince silinir.
  - 40 sn'den uzun duran araç silinir.
- Sürüş:
  - Takip mesafesi 6 m + 1.6 sn.
  - Yavaşa takılan araç hızlı şeride geçer, yol boşalınca geri döner; kamyonlar hep sağa döner.
  - Hızlar: şehirde (ilk 16 km) 40–60 km/h; yolda yavaş şeritte 80–97, hızlı şeritte 100–122, kamyonlar 70–85.
- Otobüs iki şekilde engeldir:
  - Rota mesafesine göre, şeridindeyse.
  - Dünyadaki gövdesine göre: `BusInTheWay` her aracın 30 m ilerisine bakar. Rota şehirde kendi üstünden döner; km 0.04'te park eden otobüs km ~0.72'deki yolun üstünde durur.
- Araçlar kinematik Rigidbody + BoxCollider'dır. Yeni doğan araç ışınlanır, `MovePosition` ile sürülmez. Eski bir hata: orijinden süpürülen gövde otobüsü itiyordu.
- Testte (otobüs park halinde ve 72 km/h'de giderken): otobüs itilmiyor, araçlar iç içe geçmiyor, pencere otobüsle kayıyor.
- Modeller: `Assets/Models/vehicles/traffic/Traffic_{Hatchback,Sedan,Wagon,SUV,Taxi,Van,Pickup,Minibus,BoxTruck,Semi}.glb`.
  - Ön +Z (Blender -Y), orijin alt merkez.
  - `Wheel_*` parçaları döner. glTFast lastik ve jantı aynı adlı alt objelere böler, bu yüzden sadece en üstteki `Wheel_*` döndürülür. Yarıçap modelden okunur.
  - `Car_Paint` materyali boyanır, taksi sarı.
  - Model yoksa placeholder kutular kullanılır.

### Rota binaları (2026-10-01, batch kurulum + probe ile doğrulandı, oyunda görülmedi)

- Rotanın "Buildings" mesh'i 903 düz kutu. glTFast bunu materyale göre alt objelere böler: çatılar "Buildings"te, duvarlar `Buildings_1…7`'de.
  - Kat yüksekliği 3.1 m; duvar yükseklikleri 3.5 / 6.6 / 9.7 / 12.8 / 15.9 m…
  - Tipik taban 22 × 15 m. %77'si ilk 10 km'de (Ankara).
- `SetupRouteBuildings` kutuları birleşik parçalara ayırır; her biri için en küçük dikdörtgeni (1° tarama), tabanı, duvar yüksekliğini ve türünü bulur.
  - Model seçimi kat sayısına, sanayide alana göredir; cami ayrıdır.
  - Uzun ve derin parseller kopyalarla döşenir: ölçek 0.5–2.
  - Ön cephe (model +Z) en yakın yol noktasına döner. Duvar rengi `Bld_Wall` materyaline, glTFast `baseColorFactor` ile verilir.
  - Yol bandına (-29.5…+10.3 m) taşan kopya atlanır.
  - Eski kutular gizlenir; hiç yerleşim yoksa kutular kalır.
- `RouteBuildings` (rota kökünün altında) yerleşimleri tutar ve Awake'te oluşturur. LODGroup, ekranda %1.2'nin altında kalan binaları çizmez. Q ile rotayla birlikte gizlenir.
- Sonuç: 903 kutu → 2.041 model, 9'u yol üstünde olduğu için atlandı.
- Modeller: `Assets/Models/environment/buildings/Bld_*.glb`, 10 adet.
  - Ön cephe Blender -Y, orijin taban merkezi.
  - Boyutlar `BuildingModelSizes` tablosundadır.

### Sabit rota: Ankara – Kırıkkale (2026-09-29, batch kurulum + collider probe ile doğrulandı, oyunda sürülmedi)

- Yol üretimi tamamen kapalı: `RoadGenerator.generateRoad = false`, RoadModules prefab'ı artık kurulmuyor (kod duruyor). Rota okunamazsa otobüsün yolu olmaz, `[Route]` hatası loglanır; üretime geri dönülmez.
- Batch kurulum logu: `[Route] 9327 points, 74,5 km, carriageway 12,0 m, 10 colliders, bus at (-15.94, 0.41, 36.85)`. Probe: km 1/10/30/50/70/74.4'te aşağı ışın Road_Asphalt'a çarpıyor, yükseklik merkez çizgisiyle aynı.

- Kullanıcı isteği: yol üretimi askıda. Yerine `Assets/Models/environment/AnkaraKirikkale_Road.glb` kullanılır.
  - Rota 74.4 km. Mareşal Fevzi Çakmak Cd. (km 0, orijin) → Kırıkkale 736. Sokak.
  - Yaklaşık 26 bin node: bölünmüş yol, binalar, benzinlikler, duraklar, ağaçlar, km taşları ve navigasyon işaretleri (`00.35km_roundabout_...`).
- Enine kesit (Road_Asphalt merkezine göre, sağ +):
  - Bizim yön 12 m (±6).
  - Sağ banket 6–8.5, sağ bariyer 9.3.
  - Orta refüj -8…-12, beton bariyer -10.
  - Karşı yön -14…-26.
  - Zemin ±100 m.
- `PlayerSceneSetup.SetupFixedRoute`:
  - Modeli prefab instance olarak `Route_AnkaraKirikkale` adıyla koyar.
  - Yol, banket, refüj, bariyer ve zemin parçalarına MeshCollider ekler. Kenar bariyerleri görseldir, çünkü duraklar sağ banketin üstüne kurulur.
  - Road_Asphalt vertex'lerinden merkez çizgisini çıkarır: kesit başına kenar çifti, tekrarlar atılır.
  - Otobüsü km 0.04'te sağ şeride koyar. 250 m'lik zemin düzlemi silinir.
- `RoadGenerator` sabit rota modu (`fixedRoute` doluysa):
  - Üretim ve inşa kapalıdır.
  - `ProgressAlong`, `SampleAhead` ve `RecoverIfFallen` rotadan yanıtlar. Arama son noktanın ±150 düğüm çevresinde yapılır, yükseklik farkı cezalıdır (üst geçitler için).
  - `ServerResetUnderBus` otobüsü bulunduğu yerde şeride hizalar. Rotadan uzaksa ya da sona 4 km'den az kaldıysa başa alır.
  - Düşme eşiği: yolun 8 m altı.
- Bilinen risk: orijinden 58 km'ye kadar gidilir. Float hassasiyeti ~4 mm'ye düşer; titreme olursa floating origin gerekir.

### Yol ve yol kenarı (2026-09-29, batch testiyle doğrulandı)

- `RoadGenerator` artık bir NetworkBehaviour. Yolu sunucu kurar: 8 m aralıklı düğümler, 600 m ileri, 150 m geri, en fazla 1.5°/düğüm hafif rastgele kıvrım.
  - Düğümler `NetworkList` ile tüm peer'lara dağıtılır; her peer aynı yolu ve aynı dekorları kurar (dekor yerleşimi düğüm indeksinin hash'iyle belirlenir).
  - Otobüs yolu takip etmek zorunda. Yoldan 60 m uzaklaşırsa yol otobüsün altından yeniden kurulur.
- Yol 12 m genişliğinde, trafik sağdan. Otobüs sağ şeritte, merkez çizgisinden yaklaşık 4.5 m sağda.
  - Her sefer başında yol, otobüsün sağ yanı kaldırıma 0.2 m kalacak şekilde otobüsün altından yeniden kurulur.
  - Yolun iki yanında 120 m çim şerit var, yere collider'lı.
  - Kenar çizgisi ve kesikli orta çizgi mesh olarak üretilir.
- Dekorlar: `Assets/Models/environment/RoadsideProps.glb` → `Assets/Prefabs/RoadsideProps.prefab` (malzemeler `Assets/Materials/Environment`). Dekorların collider'ı yok.
  - Düzen: 200 m'lik bloklar halinde bariyer ya da kenar direği, ara sıra lamba; tarlada ağaç, çalı ve kaya.
  - Her km'de kilometre taşı. Düğüm indeksi 150'ye bölümünden 75 kalan düğümlerde varış şehri ve kalan km'yi gösteren yön tabelası; sadece sürüş fazlarında kurulur.
  - Durak konunca çevresindeki yol parçaları yeniden kurulur ve durağın 25 m çevresinde sağ taraf boş kalır.
- Duraklar ve radar yolun sağ kenarına yerleşir (`RoadGenerator.SampleAhead`). Radar tabelası `Prop_SpeedSign`.
- Hata düzeltmesi: mola tesisi varışta kayboluyordu (`Arrive` durak kaydını siliyordu). Artık durak kalkışta (`Depart`) siliniyor.

### Mola tesisi modeli ve yoldan düşme (2026-09-29, batch testiyle doğrulandı)

- Mola tesisi: `Assets/Models/stops/RestStop.glb` → `Assets/Prefabs/RestStop.prefab`. `TripManager.restStopModel` alanına bağlı.
  - Aynı `Point_BusDoor` kuralı geçerli.
  - Molada yolcular `Point_Stroll_*` noktalarına dağılır (1 m saçılmayla).
  - "MOLA TESİSİ" yazısı pylon'a (`Point_SignText`, +X'e bakar) ve cepheye (`Point_FacadeText`) yazılır.
  - Collider: Platform, Plaza ve Pylon tek kutu; Building ve WC mesh parçası başına kutu (saçak altı açık kalsın diye). Çay bahçesi ve banklar collider'sız.
  - Tesisin çevresinde 35 m yarıçapta, yoldan 38 m içeriye kadar dekor konmaz.
- Yoldan düşme:
  - Eski yol 12 m'ydi ve zemin düzlemi dışında boşluk vardı.
  - Yeni yolda parça collider'ları komşularına 5 m taşıyor; kıvrımlarda çim kenarında açılan kama boşlukları kapandı.
  - Güvenlik ağı: simüle eden peer'da otobüs y < -3 olursa yolun en yakın noktasına, sağ şeride geri konur (`RoadGenerator.RecoverIfFallen`).
  - Test: 120 km/h'de 25 sn sağa sola manevra, düşme yok.

### Yol modülleri (2026-09-29, batch testiyle doğrulandı)

- Model: `Assets/Models/environment/RoadModules.glb` → `Assets/Prefabs/RoadModules.prefab`. Mesh'ler `Assets/Prefabs/RoadModuleMeshes/`'e okunabilir kopya olarak kaydedilir, çünkü vertex'ler çalışma anında okunuyor.
- Modüller 8 m uzunluğunda. Modül uzayında yol boyu -X, sağ taraf +Z.
- `RoadGenerator.AddModule` vertex'leri iki düğüm arasında büker: t = -x/8 ile düğümler arası lerp, yanal ofset sağ vektörlerin lerp'i boyunca; yükseklik +0.02 m.
- glTFast bir modülü malzeme başına ayrı alt objelere böler. `ReadModule` hepsini tek mesh'te birleştirir; her malzeme ayrı submesh olur.
- Seçim:
  - Durak önünde (bus stop ±9 m, mola ±17 m) `Road_BusStop`.
  - 200 m'lik blokların %25'i `Road_NoPassing`.
  - Parçaların %12'si `Road_Patched`, gerisi `Road_Straight`.
- Collider'lar değişmedi: kodla üretilen düz kutular. Kodla üretilen yol mesh'leri `Road:` önekiyle adlandırılır ve parça silinince onlar da silinir.

## Denenip başarısız olanlar ve düzeltmeleri

| Sorun | Sebep / Düzeltme |
|---|---|
| `Text.richText` derlenmedi | Doğru property `supportRichText`. |
| Koltuklar yanlış yere geldi | Kullanıcı node isimlerini değiştirmiş veya birleştirmişti. İsim + konum tespitine ve koridordan bölmeye geçildi. |
| Otobüs pembe görünüyor | Sahne eskiydi ve materyaller dışarıdaydı. Sahne yeniden kuruldu, materyaller projeye alındı (`Assets/Materials/Bus`). |
| Oyuncu koridora sığmıyor | CC ve figür küçültüldü. |
| Merdiven çıkılamıyor | Görünmez rampalar eklendi; slope 60, step 0.45. |
| NPC'ler otobüsün etrafından dolaşıyor veya gövdeye giriyor | `BusInterior.RouteAround` eklendi (görünürlük grafı + Liang–Barsky). |
| Otomatik vites kalkışta küçük vitese atıyor | Otomatik mod başlangıç vitesinin altına inmiyor. |
| Motor loop'unda tık sesi | Darbeler yarım aralık kaydırıldı, 1 ms attack eklendi. |
| TripManager derlenmedi | `unchecked` C# anahtar kelimesi. Değişken adı `uncheckedTickets` yapıldı. |
| Kapı açıkken de geçilemiyor | DoorPanel collider'ı iki kez ekleniyordu; genel döngüden çıkarıldı. |
| Yeni modelde `Body.001` sıfır kalınlıkta, geçişi kapatan collider oluyordu | Artık kapı kanadı olarak işleniyor. |

## Mevcut durum

### Commit'lenmiş ve batch testte doğrulanmış (`a1c9147`)

- Yolculuk döngüsü: `TripManager` / `TripHud`.
- İçinde yürünebilen otobüs.
- 12 vitesli şanzıman ve motor sesi.
- Kapı interlock'u. Kapı kapalıyken geçilemiyor, açıkken geçilebiliyor.
- Her yolcuya farklı bilet koltuğu atanıyor.

### Yazılmış ama henüz derlenip test edilmemiş

Unity açıktı, o yüzden derlenemedi.

- `Assets/Scripts/ModelFit.cs` (yeni): modeli verilen yüksekliğe sığdırır, collider'larını siler.
- `Assets/Scripts/Refreshments/DrinkProps.cs`, `DrinkVisual.cs` (yeni): bardak (sıvı diski doluluğa göre iner/çıkar) ve kolonya şişesi.
- `ProceduralAudio.AirHiss` (yeni).
- `BusInterior.cs`: kayar kapı animasyonu (önce dışarı, sonra yana) ve kapı tıslaması (`ApplyDoors`, `PrepareDoors`, `PoseDoors`).
- `PlayerSceneSetup.cs`:
  - `DoorLeafFor` ile modelden kapı kanadı tespiti.
  - `CreateDispenser`: tezgâh, kettle modeli, bardaklar, sürahi ve şişeler.
  - `SetupDrinkProps`.
- `PlayerController.cs`: eldeki içecek `DrinkVisual` ile yeniden kuruluyor. Doluluk `UpdateCupVisual` ile gösteriliyor.
- `HumanoidLimbAnimator.cs`: oturma ve kalkma 0.45 saniyede yumuşak geçiyor; kol sallanması da yumuşatıldı.

### Yeni otobüs modeline uyarlama (derlendi, sahnede test edilmedi)

- `PlayerSceneSetup.cs` yeni modele göre yeniden yazıldı (yukarıya bakın). Unity açık olduğu için batch'te çalıştırılamadı; editör script'leri Unity DLL'lerine karşı ayrı derlendi, hata yok.
- Kurulum sonrası konsolda `[BusInterior] 32 seats ... 2 doors ... galley found` satırını kontrol et.

## Sıradaki adımlar

Kullanıcının son isteği: "kalanları da yap".

1. ~~Kafaya göz~~ — İnsan modeli geldi, artık gerekmiyor.
2. **Passenger.cs**:
   - Koltuğa yumuşak yerleşme: koltuk değişince başlangıç pozunu kaydet, LateUpdate'te ~0.6 saniyede koltuk pozuna blend et.
   - Baş takibi: oturan yolcu 3.5 m içindeki muavine başını çevirsin (±70° sınır).
   - İkram edilince:
     - `ServedClientRpc(drink)` ile bardağı `DrinkVisual.Create` kullanarak ele al (local ~(0.12, 1.15, 0.28)).
     - ~5 saniyede bir yudum alsın.
     - Bardak ~20 saniye sonra kalksın (kolonyada ~3 saniye).
3. **Kapı kuyruğu** — `BusInterior`, sunucu tarafı:
   - `JoinDoorQueue` / `LeaveDoorQueue`.
   - `QueueSlotWorld(i) = DoorOutsideWorld + DoorSideWorld * 0.9 * i`.
   - `TryEnter()`: `entryFreeAt = now + 1.6 s`.
   - `NpcFollower`: 7 m içinde kuyruğa girsin, sadece sıradaki ilk kişi binsin. `MarkLeftBehind` kuyruktan çıkarsın.
4. **Aralıklı iniş** — `TripManager`:
   - `BeginRestStop` / `BeginLeaving` çağrılmadan önce follower'ları koltuğun kapıya uzaklığına göre sırala.
   - Her birine i × 1.4 s gecikme ver.
   - `NpcFollower`, Seated durumundayken bekleyen iniş zamanını kontrol etsin.
5. **PlayerController**:
   - Yatay ivme yumuşatması: hızlanma ~25 m/s², yavaşlama ~30 m/s². Adım dökülme eşiğini buna göre gözden geçir.
   - FPS'te hafif head bob.
   - `ApplyCameraMode` / `EnterVehicle` içinde kamera snap yerine hedef konum ve rotasyona lerp.
6. **Derleme ve sahne**:
   - Unity kapalıysa (son kontrolde kapalıydı) batch modda derle ve `SetupPlayer` çalıştır.
   - Log'da `error CS` ara.
   - Yeni modelde doğrula:
     - Kapı kanadı tespiti.
     - Sağ taraftaki yolcu kapısı.
     - Kapıdan geçiş (açık ve kapalı).
     - Tezgâhlar.
7. Geçici probe'u sil, `graphify update .` çalıştır, kullanıcıya Türkçe rapor ver.
8. Commit yalnızca "commit and push" gelirse. Yukarıdaki hariç tutulacak dosyalara dikkat et.

## Faydalı referanslar

- Batch probe ile ölçülen geometri (eski model):
  - Zemin y = 1.9, yer ≈ -0.07.
  - Koridor z ≈ -18.30.
  - 32 koltuk.
- Ses analizi için Python venv (soundfile kurulu): `C:/Users/arda0/AppData/Local/Temp/claude/c--Users-arda0-OneDrive-Masa-st--Muavin-Sim/ec9eb539-baca-41c2-9b32-2ff39dc9e435/scratchpad/venv`.
  - Oturuma özel bir klasör, silinmiş olabilir.
- Önceki konuşmanın tam dökümü: `C:\Users\arda0\.claude\projects\c--Users-arda0-OneDrive-Masa-st--Muavin-Sim\ec9eb539-baca-41c2-9b32-2ff39dc9e435.jsonl`

## Kokpit kamerası ve analog göstergeler
- Sürüş sırasında V tuşu takip kamerası ile kokpit (sürücü gözü, `Point_DriverEye`) arasında geçiş yapar. Yürürken FPS moddaysan sürüşe kokpitte başlarsın. Kokpitte bakış otobüsle birlikte döner (yaw ±160°) ve kendi gövden gizlenir (`PlayerController.ApplyDriveCamera`, LateUpdate).
- `DashboardGauges` (Bus): devir 0-3000, hız 0-160 km/h, turbo 0-3 bar.
  - İbreler 12 yönünde dinlenir (orta değer) ve saat yönünde ±135° tarar.
  - Turbo basıncı devir ve gazdan gecikmeli hesaplanır (spool up 0,9 sn, down 0,35 sn; en fazla 2,4 bar).
  - Motor açılınca ibreler bir kez tam tur atar (self-test).
- Kurulum (`SetupGauges`): modelde `Gauge_Needle_Rpm/Speed/Boost` varsa onları kullanır. Dönüş ekseni, ibrenin en ince ekseni olur (sürücüye bakan yön). Yoksa direksiyonun üstünden görünen yere geçici bir `GaugeCluster` kurar.
- Model geldi: `Gauge_Cluster` ve `Gauge_Needle_*` (`Bus_Big.glb`, `Bus_Coach_HD` altında). Kokpit ekran görüntüsüyle doğrulandı. Model malzemelerinin `emissiveFactor` değeri artık URP `_EmissionColor`'a aktarılıyor (yalnızca yeni oluşturulan .mat dosyalarına).

## Kapak detayları, kapılar, camlar
- `MountHatchDetails` (kurulum): gövde mesh'lerinde olup bir kapağın dış yüzünde duran üçgenleri kapağa taşır. Bunlar bagaj kapaklarındaki turuncu yan lambalar (`Lights_SideMarkers`) ile motor kapağındaki plaka ve stop lambası parçalarıdır. Gövdenin kalan kısmı ve taşınan parçalar `Assets/Models/busses/Generated/BusHatchDetails.asset`'e yazılır ve her kurulumda yeniden üretilir. Detayları zaten kapağın çocuğu olan bir modelde taşınacak bir şey kalmaz.
- Kapı kanatları: genişlik artık otobüsün kendi ekseninde, kanadın tüm parçalarından ölçülüyor. Eski dünya-eksenli ölçüm, otobüs döndürülmüşken ~0,47 m çıkıyordu (gerçek 0,84 m), bu yüzden kapılar yarım açılıyordu. Ön kapı 1,0 kanat genişliği kayar (`frontDoorSlide`), orta kapı 0,95 kayar (`doorSlide`).
- Cam: `Bus_Glass.mat` ilk modelden kalma buzlu beyazdı (%80 opak, pürüzlü, premultiplied, specular iş akışı). `MakeWindowGlass` her kurulumda şu ayarları uygular: (0,13, 0,16, 0,16) renk, alfa 0,25, smoothness 0,95, metallic iş akışı, premultiply kapalı.

## Saat ve hava durumu
- `WorldEnvironment` ("Environment", sahneye yerleştirilmiş NetworkObject) saati ve havayı yönetir.
  - Saat sunucuda ilerler: 80 sn = 1 oyun saati (takografla aynı), başlangıç 09:00. Sunucu her saniye `netHour` yazar; istemciler arada saati kendileri yürütür ve kayarsa düzeltir.
  - `netTimeScale` (x1/x10/x60/dur) ve `netWeather` (Güneşli/Bulutlu/Yağmurlu) senkronize edilir.
- Görüntü her eşte hesaplanır. Hava geçişi 10 sn'de karışır.
  - Güneş: 06:00-20:00 arası yükselip alçalır, alçakken turuncudur; gece yerini mavi ay ışığı alır.
  - Gökyüzü: prosedürel kopya (`Assets/Materials/Environment/Sky.mat`).
  - Ortam ışığı (Trilight) ve doğrusal sis.
  - Kapalı gök: kameraya bağlı, sis renginde, yarı saydam bir kubbe. Prosedürel gökyüzü kalınlaşınca turuncuya döndüğü için bu yol seçildi.
  - Bulutlar: model yoksa küre kümeleri (yer tutucu).
  - Yağmur: dünya uzayında parçacıklar, çarptığı yüzeyde kaybolur (otobüs çatısı kabini kuru tutar). Gece parlaklığı düşer.
  - Yağmur sesi: otobüs içinde boğuk duyulur.
  - Islak yol: Asphalt/Road malzemelerinin kopyalarında smoothness artar, sonra yavaşça kurur.
- `BusExteriorLights`: Lights_Head'deki iki spot far. Motor çalışırken karanlıkta veya yağmurda yanar; lensler de parlar.
- `BusWipers`: yağmurda ve sürücü varken silecekler süpürür. Modelde `Wiper_L`/`Wiper_R` varsa onlar kullanılır; yoksa tek parça `Wipers` mesh'i ikiye bölünür (`Generated/BusWipers.asset`, pivot dış uçta).
- Dev tools (P): hava butonları, saat slider'ı, zaman hızı. Sürüş HUD'unda saat ve hava görünür.
- Modeller geldi ve batch probe ile doğrulandı: `Clouds.glb` (`Cloud_01..06`, model ölçeği 0,7–1,4×) ve `Bus_Big.glb`'de `Wiper_L`/`Wiper_R` (tek parça `Wipers` kaldırıldı, bölme yolu artık kullanılmıyor).

## Turbo ve tork eğrisi
- `VehicleDrivetrain` tork eğrisi OM470 benzeri bir motora göre şekillendirildi: 1100–1400 d/dk'da 1350 Nm plato; güç 1400–1800 arası ~205 kW'ta düz; 1900'den sonra governor düşüşü, 2050'de kesme. Değerler 8 t kütleye göre ölçeklendi (gerçek 2100 Nm / 13 t ile aynı tork/ton).
- Turbo:
  - `BoostBar`, devre bağlı tutulabilen basınca (`boostByRpm`, wastegate 2,5 bar) ve gaza doğru gecikmeyle ilerler. Dolma süresi 800 d/dk'da 1,6 sn, 1600 d/dk'dan sonra 0,45 sn. Yük kalkınca 0,8 sn'de boşalır, yani vites değişiminde yarısı kalır.
  - Tork, havayla sınırlanır: `min(gaz × eğri, eğri × lerp(0,45, 1, basınç/gereken))`.
  - `Vehicle.TurboBoostBar` senkronize edilir. Gösterge ve turbo sesi bunu kullanır.
- Ölçüm (boş, tam gaz): 0–50 km/h ≈ 10 sn, 0–65 km/h ≈ 15 sn. Vites sonrası tork ~850–1080 Nm'den 1200 Nm'ye çıkar.
- Bagaj ve motor kapağı sesi artık tıslama değil, mandal "klonk" sesi (`ProceduralAudio.Clunk`). Hava tıslaması yalnızca vites değişiminde ve yolcu kapılarında var.

## Bagaj bölmeleri düzeltmesi
- Modelde üç bölme var (`BayVolume_A/B/C`), kurulum yalnızca A ve B'yi okuyordu. Arka bölme (C) için ızgara ve duvar açıklığı oluşmuyordu, L3/R3 kapakları da bir bölmeye bağlanmıyordu. Artık üç bölme kuruluyor; kapak eşlemesi 0,1,2,0,1,2.
- Gövde alt plakası (`BottomPlate`, tekerlek merkezi yüksekliğinde) bölme tabanlarının üstündeydi. Alçak bagajlar (küçük çanta 14 cm) plakanın içinde kalıyordu ve nişan ışını önce plakaya çarptığı için R ile çıkarılamıyordu. Plaka artık en alçak bölme tabanının altında.
- Orta kapının merdiveni C bölmesinin kapı tarafına giriyor. `BaggageCompartment.BlockSolidCells`, otobüsün katı collider'larıyla çakışan hücreleri kalıcı olarak kapatıyor (C'de 246 hücre). Bu hücrelere bagaj konmuyor, üstlerine de istiflenmiyor. C'ye sol (L3) kapaktan erişiliyor.
- Yerleştirme sırasında konsolda görülen hata batch testlerinde yeniden üretilemedi (yerleştirme, geri alma ve biniş akışında hata yok).

## Dizel tıkırtısı
- `VehicleEngineAudio`'ya ayrı bir "DieselClatterSound" katmanı eklendi. Motor sesiyle aynı döngü uzunluğunda ve aynı ateşleme zamanlarında çalışır; pitch'i motor sesiyle aynıdır, birlikte başlar.
- Her ateşlemede iki ses var: önce enjektör tıkı (~3 ms önce, 5–9 kHz), sonra yanma vuruntusu (1,8–7,5 kHz çatırtı + 2,35/3,72/5,18/6,6 kHz metalik blok rezonansları). Silindirden silindire hafif farklı.
- Kendi alçak geçiren filtresi 7 kHz; motorun 900–3200 Hz filtresi tıkırtıyı yutmasın diye ayrı.
- Ses düzeyi `clatterVolume` 0,2. Rölantide tam; 900→1900 d/dk arasında %35'e iner; gazla biraz artar.

## Geliştirici menüsü (P)
- P menüsü iki sütunlu; ekranla ölçeklenir (referans 1600×900; sütunlar satır yüksekliklerini LayoutElement'ten alır).
  - Sol sütun "Ayarlar": hassasiyet, ses, FPS, konum, konumu sıfırla, kapat.
  - Sağ sütun "Geliştirici", üç bölüm:
    - **Dünya:** hava, saat, zaman hızı.
    - **Kariyer:** +1.000 / +10.000 / −1.000 TL, seviye +1/−1, kariyeri sıfırla.
    - **Otobüs ve yol:** motoru onar/boz, lastikleri yenile/patlat, ikramları doldur, başlangıca al, takografı sıfırla, polis çevirmesi.
- Kariyer her makinede yereldir (`CareerProgress.DevAddMoney/DevChangeLevel/DevReset`, PlayerPrefs). Seviye değişimi XP'yi o seviyenin başına ayarlar.
- Otobüs ve yol komutları `DevCommands` ile sunucuda çalışır ("Environment" NetworkObject'inde, `RunServerRpc`); sonuç herkese toast olarak gösterilir. Yardımcı metotlar: `BusEngine.ServerDevSetFault`, `TireSystem.ServerDevNewTires/ServerDevBurst`, `TripManager.ServerDevBusToStart/ServerDevPoliceAhead`.
- Dikkat: editörde Play, kullanıcının gerçek kariyer kaydını (PlayerPrefs) kullanır. Test ederken para/seviye butonları kaydı değiştirir.

## Sürüş cilası: sesler, sinyal/korna, retarder, yakıt, gece, ön cam yağmuru
- **Tuşlar (sürerken):** Z/X sol/sağ sinyal, B dörtlü, K korna (basılı), fare tekerleği retarder kademesi (aşağı: artır), J retarder kapat.
  - Durumlar `Vehicle`'da owner-write NetworkVariable: `netSignal`, `netHorn`, `netRetarder`, `netHandbrake`.
  - Sinyal, direksiyon o yöne >12° dönüp <3°'ye gelince kendiliğinden kapanır.
- **BusSignals:**
  - Lambalar `Blinker_FL/RL/SL` (sol) ve `Blinker_FR/RR/SR` (sağ); modelde yoksa köşelere geçici amber lensler konur.
  - Gösterge lambaları `Lamp_Turn_L/R`, `Lamp_Retarder`, `Lamp_Handbrake`, `Lamp_LowFuel` (modelde varsa).
  - Röle tık-tak sesi ve iki tonlu havalı korna.
  - Sunucuda kornaya basılınca `TrafficManager.ServerHonk`: önündeki 60 m içindeki aynı şeritteki araç müsaitse şerit değiştirir ve hızlanır.
- **Durak kuralı (TripManager):**
  - Durağa yanaşırken son 150 m'de sağ sinyal (veya dörtlü), kalkarken sol sinyal beklenir.
  - Verilmezse yolcular −6 memnuniyet alır, duyuru yapılır, rapora "Sinyalsiz durak manevrası" yazılır.
- **Retarder (Vehicle):**
  - 5 kademe; şanzıman üzerinden en fazla 11 kN, güç sınırı 220 kW, 20 km/h altında söner. Gaz basılıyken devre dışı, sabitleyiciyi kapatır.
  - Ölçüm (45 km/h, 1,5 sn): serbest −1,5 km/h, kademe 5 −8,2 km/h.
- **BusRoadAudio:** lastik uğultusu, ıslak yol sıçrama sesi (`WorldEnvironment.Wetness`), rüzgâr (hızın karesiyle), retarder uğultusu. Hava freni sertçe tutulup bırakılınca "pşşt"; el freni çekilince ve indirilince hava boşaltma sesi. Dinleyici kabindeyse yol sesleri boğuk ve kısık.
- **BusFuel:**
  - Depo 220 L, %55 ile başlar.
  - Tüketim motor gücünden: özgül tüketim 195 g/kWh × düşük yük ve yüksek/çok düşük devir cezaları, + rölanti, × 1,5 oyun ölçeği (90 km/h sabitte ~27 L/100 km).
  - Tüketimi owner hesaplar ve yazar. Doldurmayı sunucu yapar (`FillServerRpc`): pompaya 18 m içinde ve durmuşken 8 sn, 12 TL/L, rapora "Yakıt".
  - Depo biterse motor durur. %15'te uyarı ve `Lamp_LowFuel`.
  - `Gauge_Needle_Fuel` varsa göstergede (E..F ±60°), yoksa HUD'da yüzde, litre ve anlık L/100 km.
- **FuelPump (TripManager.BuildFuelStation):**
  - Otogar ve mola yerlerinde; durak yerelinde (15,5, 0, 1,6), otobüsün hemen arkasında kaldırımda, kalkış yarıçapı içinde.
  - Durak modelinde `Point_FuelPump` varsa oraya konur.
  - Model: `Assets/Models/stops/FuelStation.glb` (yoksa yer tutucu ada + 2 pompa).
- **Gece:**
  - Ay ışığı ve gece ortam ışığı artırıldı.
  - `StreetLights` (Environment'ta): rotadaki 754 `Point_Light`'tan kameraya en yakın 18'ine spot ışık; `Env_LampLight` camları parlar.
  - Otobüs: tavan şeritleri parlar, koridor boyunca 4 nokta ışık, gösterge paneline yumuşak bir ışık (`BusExteriorLights`).
  - Trafik: karanlık veya yağmurda `Car_Headlight`/`Car_Taillight` parlar (MaterialPropertyBlock), kameraya en yakın 6 araca gerçek far.
- **WindscreenRain:**
  - Ön cam düzlemi, cam mesh'inin öne bakan üçgenlerinden kurulumda hesaplanır.
  - Yağmurda damlalar (hızla artar, en fazla 260), hızda yukarı kayar. Silecek kolu üzerinden geçtiği damlaları siler, yağmur bitince kurur.
- **Modeller geldi ve batch probe ile doğrulandı:**
  - `Bus_Big.glb`: `Blinker_FL/FR/RL/RR/SL/SR`, `Lamp_Turn_L/R`, `Lamp_Retarder`, `Lamp_Handbrake`, `Lamp_LowFuel`, `Gauge_Needle_Fuel` (yakıt kadranı küme sağındaki ek kutuda).
  - `Assets/Models/stops/FuelStation.glb` (ada, 2 pompa, MOTORİN tabelası).
  - Geçici lensler artık kurulmuyor.

## İnceleme düzeltmeleri
- **Sahiplik devri (`Vehicle.TakeOverDriverState`):** otobüsün sahibi değişince (sürücü inince sunucu, ya da yeni sürücü) yeni sahip ağdaki sinyal ve el freni durumunu devralır; dörtlü açık bırakıldıysa açık kalır. Korna bırakılır, retarder 0'a iner ve ağa geri yazılır. Böylece sürücü inince istemcilerde korna takılı kalmaz, sunucu da istemcilerle aynı durumu görür.
- **Yolda yakıt biterse:**
  - L ile yakıt yardımı çağrılır: 45 sn sonra 40 L gelir, ücret 250 TL + 40 L × 12 × 1,5, rapora "Yakıt" olarak yazılır.
  - Patlak lastik varsa L önce lastikçiyi çağırır; depo boşken lastikler sağlamsa L yalnızca yakıt yardımını çağırır.
  - HUD: "YAKIT BİTTİ - L: yakıt yardımı" ve geri sayım.
  - Dev menüsü: "Depoyu doldur", "Yakıtı bitir".
- **Kariyer dev butonları:** seviye düşürme ve "Kariyeri sıfırla" açılmış yetenekleri de temizler; puanlar iade edilir, yetenek ağacı eksi puan göstermez.

## Ses ve sinyal ayarları
- Motor: `VehicleEngineAudio` "EngineGrowlSound" katmanı (homurtu).
  - Her ateşlemede derin gürültü itişi ve 45–70 Hz vuruş; silindir güçleri düzensiz, her iki ateşlemede bir ağırlaşan "lope".
  - Altında krank / 2. / 3. derece uğultusu.
  - Kendi alçak geçiren filtresi 260→480 Hz (gazla açılır). Düşük devirde ve yükte en güçlü.
  - Tıkırtı 0,2 → 0,15'e indirildi.
- Retarder yalnızca gaz pedalına basılmıyorken çalışır. Hız sınırlayıcı gazı kessin kesmesin pedal basılıysa devre dışıdır.
  - Devrede olma durumu `netRetarderActive` ile senkron.
  - Ses, `Lamp_Retarder` ve HUD buna göre değişir; HUD gazdayken "Retarder 3 (gazda bekliyor)" gösterir.
  - Ölçüm: 3. kademe gazda devrede değil (yük 0), gaz bırakılınca devrede (yük 0,60).
- Sinyal lambalarının her birinde yolu ve gövdeyi aydınlatan küçük amber nokta ışık var ("BlinkerGlow", menzil 3,2 m); lamba yanınca yanar.
- Sinyal rölesi sesi "tik-tak": çekişte keskin kontak + 2,35/4,1/6,2 kHz metal çerçeve çınlaması, bırakışta daha boğuk ve alçak; ikisinde de plastik gövde vuruşu (520/380 Hz).
- `TrafficManager`: far ışıkları ilk gerektiğinde oluşturulur, sahne kapanırken oluşturulmaz.

## Oyun hissi: menüler, ses dünyası, görsel kimlik
- **MainMenu** (çalışma zamanında kurulur, kalıcı):
  - Başlık ekranı: otobüsün etrafında dönen kamera ("MenuCamera", kendi kökünde) ve menü müziği.
  - Butonlar: Devam Et / Yeni Kariyer / Çok Oyunculu / Ayarlar / Çıkış.
  - Yeni Kariyer: isim + firma (`PlayerProfile`); kayıtlı kariyer varsa sıfırlanır (uyarılır).
  - Tek oyunculu: `MultiplayerMenu.StartPrivateHost` (LAN'da yayınlanmaz). Çok Oyunculu, Türkçeleştirilmiş lobiyi açar.
  - Yükleme ekranı: oyuncu ve sefer hazır olana kadar (en az 3 sn) ipuçlarıyla.
  - `MainMenu.ReturnToMainMenu`: NetworkManager'ı kapatıp yok eder, iki kare bekler, sahneyi yeniden yükler (eski NM yeni olanın Singleton kaydını silmesin diye).
- **SettingsMenu:**
  - ESC: fare, ana ses, müzik/radyo, arayüz efektleri, görüş açısı (FPS, 50–100°), TPS kamera uzaklığı (×0,6–2); Devam / Kontroller / Ana menü / Oyundan çık.
  - P: geliştirici paneli.
  - Panellerden biri açıkken oyuncu hareket etmez ve bakmaz.
  - `PlayerController.FieldOfView` / `CameraDistance` PlayerPrefs'te.
- **Ses:**
  - `GameAudio`: müzik ve efekt sesleri, butonlara otomatik tık sesi, seviye atlama ve sefer sonu jingle'ı, menü müziği.
  - `AmbientSound`: duraktaki kalabalık, otogar anonsları (Tolga TTS, ding-dong + PA filtresi), gündüz kuşlar.
  - `TrafficManager`: en yakın 6 araçta motor/lastik uğultusu (Doppler).
  - `BusRadio`: Kapalı / Muavin FM / Türkü Radyo / Haber Radyo. Torpidodaki `RadioUnit`'e E, sürerken R. Kanal senkron; kanal tanıtımı + jingle + karışık parçalar; `Resources/Audio/Radio/<Kanal>/` klasörüne eklenen parçalar da çalınır.
  - Ses dosyaları: `Assets/Resources/Audio/` altında. Anons ve haberler Windows "Microsoft Tolga" TTS ile; müzik ve jingle'lar Python ile sentezlendi (geçici, değiştirilebilir).
- **Görsel kimlik:**
  - Font Rubik (`Resources/Fonts`, OFL) → `UiTheme.Font`, tüm UI ve 3D yazılarda.
  - 3D yazılar artık derinlik testli (`Resources/Shaders/Text3D.shader`, `UiTheme.Text3DMaterial`); sahnedeki TextMesh'ler oyun başında buna geçirilir.
  - Post-processing: oyuncu kamerasında açık + SMAA. Profilde Bloom 0,55, ACES, renk ayarı, vinyet 0,24.
- **Bildirimler:** yuvarlak şerit + ikon + renk (bilgi/başarı/uyarı/ceza; türü metinden çıkar, `TripHud.Toast(mesaj, tür)` ile de verilebilir). Durum satırı yarı saydam plaka üstünde.
- **Yolcular:** başlarının üstünde ikon (çay isteği / bilet / mutsuz). Yazı ve memnuniyet yalnızca oyuncu bakınca; konuşma yakındayken.
- **BusLivery:** host'un firma adı otobüsün iki yanında ve arkasında (senkron); menüde yerel profil gösterilir.
- Lobi metinleri ve sürüş komutu ("E - Direksiyona geç") Türkçe.

## Yolcu sayısı
- Seferdeki yolcu sayısı = 2 + seviye (en az 3). Üst sınır yok; yalnızca otobüsün koltukları (32) ve sahnedeki yolcu havuzu sınırlar.
- Yolcu havuzu 12 → 32 (`PassengerPoolSize`), bagaj havuzu 45 → 63 (`BagsPerSizeAndColor` 7).
- Test (seviye 40): 32 yolcu, 46 bagaj, hata yok.

## Sürüş hissi ve yolcu konforu
- İkram istekleri seyrekleşti: ilk istek 50–110 sn, sonrakiler 140–280 sn arayla (önce 15–30 / 40–80).
- Konfor cezaları hafifledi: rahat ivme 2,5 → 3,2 m/s², sert sürüş cezası saniyede 2 → 0,6 (m/s² başına), sert hareket eşiği 6 → 7,5 m/s², ceza 12 → 6.
- Direksiyon: tuş girdisi rampalanıyor (tam kilit ~0,55 sn, merkeze dönüş daha hızlı); tekerlekler SmoothDamp ile 0,12 sn gecikmeyle izliyor; dönüş hızı yüksek hızda %45'e iniyor.
- Sürücü inince:
  - Otobüs hareket halindeyse %18 frenle yumuşakça yavaşlar, durunca park freni kademeli devreye girer. Önceden tam park freni anında devreye giriyordu (20→0 km/h yarım saniyede).
  - Asıl sarsıntı oyuncunun kapsülünden geliyordu. Otobüs bu makinede simüle edilirken `Physics.SyncTransforms` yalnızca kinematik otobüste çağrılıyordu; kapsül bayat konumdan hareket edip otobüse takılıyor, otobüsü frenliyordu. Artık otobüs içindeyken her karede senkronlanıyor.
  - Ek güvenlik: `CharacterContacts` (contact modification) kapsül-otobüs simülasyon temaslarını yok sayar. Bayrak otobüsün katı collider'larında açık; kapsül tarafında Unity uygulamıyor.
  - İniş noktası, kapsülün altı zeminden 5 cm yukarıda olacak şekilde seçiliyor. Kapsül inişten 0,3 sn sonra açılıyor.

## Dünya görünümü: dokular, ot, rüzgâr, ıslak yol, ışık konileri (2026-10-03, batch kurulum + edit/play-mode render probe ile doğrulandı, oyunda sürülmedi)

- Dokular: `Assets/Textures/Ground/<Ad>/<Ad>_Color|Normal|Roughness.png` (Asphalt, Grass, Gravel, Concrete, Plaster). Blender'da procedural bake edildi, 2K, dikişsiz. Import ayarlarını `ImportGroundTextures` yapar (normal map, roughness linear).
- Rota modelinde UV yok. Bu yüzden `MuavinSim/Ground` (`Assets/Shaders/MuavinGround.shader`) dokuyu dünya uzayından yansıtır: düz zeminde yukarıdan, `_TRIPLANAR` ile üç eksenden (bariyer, balast, cephe).
  - Koordinatlar vertex'te, kameraya yakın kaydırılmış bir orijinden hesaplanır (`MuavinGroundUV`, 512 karo adım). Rota 58 km'ye uzanıyor ve float orada piksel başına ~4 mm'ye düşüyor.
  - Gürültü periyotları bu adımı böler. Değiştirirsen sıçrama olur.
  - İkinci katman (`_LAYER2`) gürültü lekeleriyle görünür: banket ve refüjde çakıl, şeritte aşınıp asfaltın görünmesi.
  - `_MuavinWetness` ile yukarı bakan yüzler koyulaşır ve parlar; `_PuddleAmount` su birikintisi verir.
- Malzemeler `Assets/Materials/Environment/Ground_*`, `Foliage_*`, `Bld_Plaster`, `Light_Cone`. `SetupWorldLook` (SetupPostProcessing'den sonra) bunları bir kez oluşturur; düzenlemeler korunur. Yeniden üretmek için `.mat` dosyasını sil.
- `RouteSurfaces` (Environment): rota ~26.000 objelik prefab instance olduğu için malzemeler sahnede override edilmez. Başlangıçta malzeme adına göre değiştirilir: Asphalt, Shoulder, RoadLine, Grass, Median, Concrete, Fuel_Ground, Ballast, Env_Leaves*. `[DefaultExecutionOrder(-100)]`.
- `RouteBuildings.facadeMaterial`: Bld_Wall* yerine sıva gelir, modelin ya da kutunun rengi korunur (MPB `_BaseColor`).
- Rüzgâr: `MuavinSim/Foliage`. Ağaçlarda ağırlık objenin orijine göre yüksekliğidir (`_WindHeight`); otta vertex color alfasıdır. `WorldEnvironment` `_MuavinWind` ve `_MuavinWindDir` global'lerini ayarlar (bulut ve yağmurla artar).
- Ot kümeleri: `RoadsideGrass` (Environment), `GrassClumps.glb`'nin 6 mesh'i, GPU instanced, GameObject yok.
  - Yol 16 m'lik parçalara bölünür, kameranın ±130 m çevresi raycast'le doldurulur. Kenarda sık, dışa doğru seyrekleşir. Uzakta zemine gömülerek kaybolur (`_FadeStart/_FadeEnd`).
  - Yalnızca rota modelinin `Ground*`/`Road_Median` collider'ları kabul edilir (`RoadGenerator.RouteRoot`). Otogarın kendi "Ground" parçası var; bu kontrol olmadan otlar otogar zemininden çıkıyordu.
  - TripManager durak kurunca `RoadsideGrass.ClearArea` ile durağın altı temizlenir (RouteBuildings ile aynı yerde).
- Sis: `ExponentialSquared`, yoğunluk = 1.63 / eski bitiş mesafesi (~%93 sis orada).
- Gün doğumu/batımı: güneş açık ve 0–6° iken bloom ×1.9'a kadar çıkar ve ısınır, `ScreenSpaceLensFlare` girer. Volume profilinin runtime kopyası kullanılır, asset değişmez. Play probe: 19:36'da bloom 0.97, flare 0.77.
- Sokak lambaları: her lambanın altında `MuavinSim/LightCone` konisi (additive, instanced, kameraya 350 m içinde). `coneIntensity` 0.12; 0.35 fazla teatral duruyordu.
- Farlar: `BusExteriorLights` kısa far cookie'si üretir (üstte keskin kesim, sağda 15° yükselen basamak).
- Otobüs: `Bus_Paint` Complex Lit, clear coat (0.95). `Bus_Chrome`/`Gauge_Chrome` metalik 1. Otobüsün ortasında realtime `PaintReflections` probe'u var (her karede bir yüz, 128 px). Near clip 7.5 m olduğu için otobüsün kendisini değil çevresini görür.
- Denenmedi / açık: gerçek oyunda FPS etkisi (realtime probe + ot) ölçülmedi. SSR, URP 17.6'da `URP_SCREEN_SPACE_REFLECTION` derleme bayrağının arkasında olduğu için kullanılmadı. Asfalt ile çim arasındaki geçiş yumuşatılmadı: modelde UV ya da vertex color yok, kenarı otlar kırıyor.

## Gece ışıkları: pencereler, farlar, selektör, sokak lambaları, tavan LED'i (2026-10-03, batch kurulum + edit-mode render + play-mode far testi ile doğrulandı, oyunda sürülmedi)

- Bina pencereleri: `MuavinSim/Window` (`Assets/Shaders/MuavinWindow.shader`), `Window_Lit.mat`.
  - glTFast her malzemeyi ayrı renderer ve mesh olarak getiriyor. `BuildingWindowMeshes` her modelin `Bld_Window`/`Bld_Shop` mesh'ini kopyalar: köşeleri ortak yüzler bir pencere sayılır, her pencereye rastgele vertex color verilir (r: hangi oranda yanacağı, g: ışık tonu, b: dükkân). Kopyalar `Assets/Prefabs/BuildingMeshes`'e kaydedilir ve her kurulumda yeniden üretilir (13 parça, 513 pencere).
  - `RouteBuildings` `windowSources` içindeki mesh'leri `windowMeshes` ile değiştirir, pencere malzemesini her kaynak rengin kopyasıyla verir. Bina başına konuma göre daha çok ya da daha az pencere yanar.
  - Saat: `WorldEnvironment.WindowsLitShare` → `_MuavinWindowsLit`: akşam %22, gece yarısına doğru %10, gece 1–5 arası %5, sabah erken %12; karanlıkla birlikte geçiş yapar. `_MuavinShopsLit`: 08–22.30 arası %90, sonra %12.
- Farlar (`BusExteriorLights`):
  - Kısa far `headlights`, uzun far `highBeams` (`HighBeam_L/R`: düz, 40° spot, 230 m).
  - Lambalar 0,8 m yükseklikte ve yola sıyırarak vurur (15 m'de ışının ~%5'i yola düşer). Eski yoğunluk 6 yolda görünmüyordu. Şimdi kısa far 12000, uzun far 26000.
  - Cookie'ler yolun dar şeridinde üstel olarak yükselir (`exp(dik × v)`), böylece yakın yol bastırılır, ışık ileri atılır. Kısa farın sağ yarısında 15° yükselen kesim var.
- Uzun/kısa far ve selektör: `Vehicle` U ile `highBeam`'i açıp kapatır, Y basılıyken `flashHeld` olur. Sahibi yazar, `netHighBeam`/`netFlash` ile herkese gider. Uzun far ışıklar açıkken çalışır; selektör motor çalışıyorsa gündüz de çalışır. Sürücü değişince selektör bırakılır, uzun far durumu korunur. Yardım ekranına (H) eklendi. Gösterge panelinde mavi uzun far lambası yok (modelde `Lamp_*` arasında böyle bir lamba yok).
- Sokak lambaları: havuz 24, yoğunluk 320, menzil 35. Batwing cookie ile yan tarafa düz altına göre daha çok ışık gider, direkler arası da aydınlanır. Eski menzil 16 m, 9 m yükseklikteki başın hemen altında bitiyordu.
- Tavan: modeldeki `Bus_CeilingLight` lamba sıraları (tavan düz, y 3,61, iki sıra) `CeilingLedStrips` ile önden arkaya 10,7 m'lik iki LED şeridine dönüşür (`CeilingLED_L/R`, `Bus_CeilingLight_LED` malzemesi). Lambaların altına sıcak nokta yapmasın diye şeridin 0,9 m altında 7 yumuşak nokta ışık var. Model değişikliği gerekmedi.

## Muavin ve otobüs düzeltmeleri (2026-10-03, batch kurulum + play-mode testleriyle doğrulandı, oyunda oynanmadı)

- Korna: `BusSignals.BuildHorn` seamless döngü oluyor. Eski kod flutter'ı fazın içinde `t` ile çarpıyordu; perde klip boyunca kayıyor, 1 sn'de başa dönüyordu ("viuw viuw"). Artık faz örnek örnek toplanıyor. Tonlar ve 7 Hz flutter 1 sn'de tam tur atıyor.
- İkram balonu: oturan yolcunun yazısı ve ikonu (`Passenger.PlaceOverAisle`) başın biraz üstünde, koridora doğru duruyor. Pencere koltukları bagaj raflarının altında (raf 2,9 m, tavan 3,61 m, zemin 1,65 m, model koordinatları). `BusInterior.AisleZ` eklendi.
- Bavul çarpması:
  - `CharacterContacts` artık yalnızca kapsül–araç temaslarını yok sayıyor (`RegisterVehicle`). Önceden kapsüllerin bütün simülasyon temaslarını sildiği için bavullar insanlardan geçebiliyordu.
  - Pickup'larda `ContinuousSpeculative` var. 12 m/s'de kapsül yarıçapı (0,22 m) kadar yol alan bavul tünelleme yapıyordu.
  - Sunucuda `PickupInteractable.OnCollisionEnter`: ≥ 9 m/s ile bir oyuncuya çarpan bavul (atan kişi 0,4 sn muaf) → `PlayerController.ServerKnockDown` → herkese `KnockDownRpc`. Oyundaki bavulların hepsi 1 kg, bu yüzden eşik momentum değil hız.
- Ragdoll: `Ragdoll` (figürde, ilk ihtiyaçta kurulur): HumanRigged kemiklerine gövde, collider ve CharacterJoint ekler.
  - 3,5 sn yerde kalır. Sahibi hareket edemez, kamera arkadan bakar, elindeki düşer.
  - Gövde nerede durduysa orada kalkar (sahibi kapsülü taşır).
  - Sürerken ve muavin koltuğunda oturan devrilmez. NPC yolcular için yok.
- Rotadaki yazılar (`LiveryOnBody`): hull sınırları aynalara kadar uzandığı için yazılar havada kalıyordu. Artık boya/cam üçgenlerine dışarıdan atılan ışınla (kendi Möller–Trumbore'umuz; geçici MeshCollider edit modunda vurmuyordu) gövdeye, 4 mm açığa, yüzeye dik konuyor.
- Arka titreme: eski modelde `EngineHatch` ve `Trim_RearLouvers` gövdenin arka yüzüyle aynı düzlemdeydi (z 6,65). Model revizyonunda (2026-10-03) gövdeden kapağın ve panjurun arkasındaki yüzler silindi; koddaki geçici 8 mm kaydırma (`LiftRearSkins`) kaldırıldı.
- Teker yalpası: model değil (aks sapması < 0,2°, göbek kayması 0 mm). `UpdateVisual` her fizik adımında dünya ekseninde `RotateAround` ekliyordu; gövdenin simüle ve interpolasyonlu dönüşü arasındaki fark birikip eğim yapıyordu. Artık açı tutuluyor ve dinlenme pozuna mutlak uygulanıyor (`spinAngle`).
- Muavin koltuğu:
  - Model revizyonunda `Seat_Muavin` yola bakıyor (0,17 / 1,05 / -5,65, glTF); koddaki çevirme kaldırıldı.
  - `CrewSeat` (E otur / E kalk; sunucu tek kişiye verir, çıkan oyuncuda boşalır). `PlayerController.SitDown/StandUp`, `netSeated` ile oturma pozu herkese görünür.
  - Kalkışta zemin aşağı ışınla bulunur (basamak ile koridor farklı yükseklikte).
- Aynalar: `BusMirrors`. Her ayna kafasının krom yüzüne (ya da varsa modelin `Mirror_Glass_L/R`'ına) bir cam quad'ı konur.
  - Sürücü gözünün cam düzlemindeki yansımasından bakan, near plane'i camda olan (oblique) bir kamera görüntüyü RT'ye çizer; görüntü yatayda çevrilir.
  - Cam 12° içe, 11° aşağı ayarlı. Göz: kokpit görünümündeki sürücünün başı, yoksa `Point_DriverEye`.
  - Yalnızca yerel kamera 25 m içindeyken render alır. Cam modeldeki `Mirror_Glass_L/R` (0,30 × 0,45 m); modelin kendi cam renderer'ı kapatılır, çalışan cam 4 mm önüne gelir.
- Uzun far göstergesi: modeldeki `Lamp_HighBeam` (`Lamp_Blue`) uzun far ya da selektörde `BusExteriorLights.dashHighBeam` ile mavi yanar.

## Arka lambalar, çok oyunculu otobüs içi senkron, insan katmanları (2026-10-03, batch kurulum + tek host play testi; iki oyunculu test yapılmadı)

- Fren ve geri vites: `BusExteriorLights.UpdateRearLamps`, senkron `BrakeAmount` ve `Gear == -1` üzerinden çalışıyor (motor çalışırken).
  - Model revizyonuyla (2026-10-03) ayrı objeler geldi: `Lights_Tail` konum lambası (farlarla sönük yanar), `Lights_Brake` (kümeler ve yüksek fren şeridi) yalnızca frende parlak. Model ayrı fren lambası vermezse kuyruk camları frende parlar. Her kümenin arkasında yola kırmızı ışık düşen bir spot var.
  - Geri viteste beyaz camlar (modeldeki `Lights_Reverse`, yoksa geçici `ReverseLens_L/R`) yanar; yola 70 yoğunlukta, 18 m menzilli beyaz spot düşer.
  - Kurulum: `SetupRearLamps`.
- Otobüs içindeki oyuncular:
  - Sebep: oyuncunun NetworkTransform'u dünya konumu gönderiyordu. Diğer makinelerde bu, otobüsün yolcunun makinesinde bir tur önce bulunduğu yere göre konumdu; hızda metrelerce geride kalma, zemine gömülme ve zıplama yapıyordu.
  - Çözüm: `PlayerController.SyncRide`. Sahip, bindiği otobüse (ayakta, direksiyonda, muavin koltuğunda) göre yerel konum ve yaw'ı yazar (`netRideBus`, `netRiding`, `netRideLocal`, `netRideYaw`). Diğer peer'ler figürü otobüse göre, kendi gördükleri otobüs içine yerleştirir (LateUpdate, NetworkTransform'un üstüne), yerel uzayda yumuşatarak.
- Otobüs hızı: sürmeyen makinelerde hız, fizik adımları arasındaki yer değişiminden hesaplanıyordu. Gövde orada yalnızca Update'te hareket ettiği için aynı kareye düşen iki adımda hız 0 çıkıyordu ("hız sıfırlama", teker takılması). Artık sürücü `netForwardSpeed` gönderiyor.
- İnsan katmanları: `Hair_Bald`, `Glasses`, yelek ve ceket vücuda 1–5 mm yakındı ve z-fighting yapıyordu. Model revizyonunda (2026-10-03) hepsi en az ~5 mm uzakta; koddaki geçici dışarı alma kaldırıldı.
- Ön kapı: merdiven boşluğunun yan panelleri ve basamaklar model revizyonunda kapatıldı (basamaktan render ile kontrol edildi).
- Arka şirket yazısı: revize modelde sabit yükseklik havalandırma ızgaralarına denk geliyordu. `ClearPaintHeight` arka pencerenin altından başlayarak yazının genişliği boyunca ışınların yalnızca boyaya değdiği ilk yüksekliği seçiyor.

## Kabin ışığı, çevirme sıklığı, build'de pembe, güç, radyo, elle yakıt (2026-10-03, batch kurulum + tek host play testi)

- Kabin ışıkları: sürücü I ile Otomatik (karanlıkta yanar) / Açık / Kapalı arasında geçer. `Vehicle.CabinLights`, sahip yazar (`netCabinLights`); `BusExteriorLights` buna göre yakar.
- Polis çevirmesi: `policeMinSpacing` 2 km. Bir çevirme bittikten sonra 2 km dolmadan yenisi kurulmaz; aradaki ihlal unutulmaz, sonraki çevirmeye kalır. Dev komutu yine anında kurar.
- Çevirme eğimde: model düz kurulmuş (konilerden biri 60 m, uyarı tabelası 90 m geride). `TripManager.SettleOnGround` her üst parçayı altındaki zemine indirir; `Point_*` işaretleri en yakın parçayla birlikte iner. Play testinde koniler zemine tam oturdu.
- Build'de pembe görünme: `GameObject.CreatePrimitive` build'de built-in pipeline'ın varsayılan malzemesini veriyor (URP'de pembe): çaydaki sıvı, radar direği. `Shader.Find` de build'de, hiçbir malzemenin kullanmadığı shader'ı bulamıyor (yağmur parçacıkları malzemesiz kalıyordu).
  - Çözüm: `RuntimeMaterials`. Runtime'da yaratılan bütün malzemeler `Resources/RuntimeMaterials` şablonlarından (Lit, LitEmission, LitTransparent, Unlit, UnlitTransparent, ParticlesUnlitTransparent) kopyalanıyor; şablonlar build'e gerekli varyantlarıyla giriyor (`SetupRuntimeMaterials`).
  - Runtime'daki bütün `CreatePrimitive` çağrıları `RuntimeMaterials.Primitive`'e çevrildi. `Shader.Find` yalnızca Resources'taki Text3D için kaldı.
  - Build'de denenmedi.
- Dev araçları (P): "Güç -%20 / +%25". `Vehicle.netPowerScale` (sunucu, %25–300) sürüş kuvvetini çarpar.
- Radyo: yeni kanallar Arabesk 95.4 (Gurbet, Yaralarim, SonOtobus) ve Yol Pop 102.8 (YolaCikiyorum, CamKenari, Muavin); Muavin FM'e SabahYolu, Mola; Türkü Radyo'ya HalayYolu, UzunHava.
  - Parçalar Python ile sentezlendi (eklemeli ve gürültü enstrümanları, makam aralıkları mikrotonal; -14,5 dBFS RMS, mono 32 kHz). Script: oturumun scratchpad'indeki `radio_synth.py`; projeye eklenmedi.
  - Kanal tanıtımları Windows'un Türkçe sesi (Tolga, WinRT) ile jingle üstüne yapıldı.
- Elle yakıt: pompada E tabancayı alır (`BusFuel.PumpServerRpc`, hortum pompanın `AnchorPosition`'ından çıkar). Otobüsün yakıt kapağında (`FuelInlet`) E takar; takılıyken 18 L/sn dolar (sahibine 0,25 sn'de bir yazılır). E ile çıkarılır, pompada E ile asılır.
  - Hortum 9 m'den fazla uzarsa ya da otobüs kalkarsa tabanca pompaya döner, o ana kadar dolan yakıtın parası yazılır.
  - Görsel: `FuelNozzleVisual` (tabanca ve sarkan hortum; tutan kişide kameranın önünde, diğerlerinde figürün elinde).
  - Modeller (2026-10-03):
    - `FuelNozzle.glb` (ağız +Z, `Point_HoseAttach`, `Point_Spout`).
    - `FuelStation.glb`: `Nozzle_1/2` yuvada, `Point_HoseAnchor(_2)`. Kod 1. pompanın çıkışını ve tabancasını kullanır.
    - Otobüs: sağ yanda `FuelFlap`, `FuelCap`, `Point_FuelInlet` (glTF z 3,2, +Z dışarı). Tabanca takılıyken kapak ve tapa gizlenir. Pompa çıkışından dolum ağzına hortum 7,9 m (sınır 9 m).
    - Çevirme parçalarının orijinleri kendi tabanlarında; `Point_SignText` tabelanın çocuğu.
    - Model yoksa: kapı tarafında geçici kapak, yer tutucu tabanca.
  - Yakıt yardımı (L) eskisi gibi otomatik.

## Cila 1: muavin koltuğu, bavul sapları (2026-10-03, batch kurulum + zemin haritası probe'u)

- Muavin koltuğu girişi kapatıyordu (şoför koltuğuyla arası 0,4 m, kapsül 0,44 m). Model güncellendi: `Seat_Muavin` artık `Platform_Muavin` (kapı tarafı duvarda, şoför koltuğunun arkasında, üstü 1,66) üzerinde, yola bakıyor; `Point_MuavinSeat` oturma noktası. Koddaki geçici kaydırma kaldırıldı; `MuavinSeatPoint` modelin noktasından (5 cm aşağı), platform `SolidParts`'ta kutu collider. Zemin/kapsül haritası: kapı → basamaklar → koridor boyunca kapsül merkezi için ~0,6 m serbest şerit (gerçek genişlik ~1 m).
- Bavul sapları pembeydi: bavul modellerinde sap primitive'inin malzemesi yok, glTFast'ın `glTF-Default-Material`'ı pembe çiziyordu. `BaggageSceneSetup.ApplyBagMaterials` bavulların malzemelerini proje URP Lit kopyalarına çeviriyor (`Assets/Materials/Bags`, bir kez); malzemesiz parça `Bag_Handle` (koyu gri) alıyor.
- Diğer modellerde malzemesiz parça: `Cartoon_Cup` ve `Cologne` (tek parça). İkisine de kodda malzeme veriliyor (`ModelFit`), pembe değil.

## Cila 2: bildirimler, ayak sesleri, kamera hissi (2026-10-03, play-mode probe)

- Bildirimler (`TripHud.Toast`) yukarıdan kayıp solarak giriyor, küçük bir "pop"la; 4,5 s kalıyor (kuyrukta başka varsa 2,6 s) ve solarak çıkıyor. Her bildirim türünün sentez zili var (`GameAudio.Notify`): başarı yükselen iki nota, uyarı iki eşit vızıltılı nota, ceza/mutsuz alçalan, bilgi tek ince çan; en fazla 0,3 s'de bir.
- Ayak sesleri (`Footsteps`, oyuncular ve yolcular, her peer'da 3D): durduğu şeye göre (otobüsün çocuğuyken otobüse göre) yürüme ölçülüyor, adım boyu 0,75 m; otobüs zemininde boğuk tok, dışarıda çakıllı. Çömelince kısık ve sık; oturan yolcu/oyuncu, yerde yatan, 9 m/s üstü (taşınma/ışınlanma) sessiz. Probe: 14,9 m'de 19 adım.
- FPS yürürken kafa sallanması (adım başına bir iniş, ayaktan ayağa hafif salınım; çömelik ve içecek tutarken daha az), durunca yumuşakça sıfırlanıyor. `PlayerController.HeadBob` (PlayerPrefs `Settings.HeadBob`); ESC ayarlarında "Kafa sallanması: Açık/Kapalı" düğmesi.
- Sürüşte görüş açısı hızla hafif açılıyor (40→110 km/s: kokpitte +4°, takip kamerasında +7°); kokpitte hızla artan hafif yol titreşimi (Perlin, ~7 mm, 0,25° roll). İnince FOV ayara dönüyor. Sürüş tarafı oyun içinde denenmedi (derleniyor).

## Cila 3: nişangah, etkileşim yazısı, çarpma sesleri (2026-10-03, play-mode probe)

- `AimHud` (yerel oyuncuya çalışma anında eklenir): ekran ortasında küçük beyaz nokta; kullanılabilir bir şeye bakınca (`PlayerController.AimingAtSomething`) amber halkaya açılıyor. Yalnızca yürürken serbest kamerada (FPS/TPS, otobüs içi) - sürüşte, otururken, yerde yatarken, menüdeyken ve sabit TPS'te yok (`CrosshairWanted`).
- Etkileşim yazısı: ekran boyutuyla ölçekleniyor (önceden sabit pikseldi, 4K'da küçücüktü), metne oturan koyu hap plaka, hafif gölge, 0,15 s'de kayarak beliriyor; baştaki tuş (" - " öncesi, en fazla 12 karakter) amber ve kalın (`AimHud.Style`). Uzun yazılar artık kesilmiyor.
- Eşyalar (bavul, kutu, içecek) bir yere çarpınca/düşünce tok bir ses: sunucu `OnCollisionEnter`'da görüyor (bağıl hız > 1,8 m/s, nesne başına 0,12 s'de bir), `ImpactClientRpc` ile herkes duyuyor; büyük eşya daha pes, sert çarpma daha yüksek.
- Ayarlar: "Arayüz efektleri" -> "Efekt sesleri" (ayak sesleri ve çarpmalar da buna bağlı); kart 880 px.
- Not: Unity'de `GetComponent<T>() ?? AddComponent<T>()` play modunda editörde çalışmıyor (sahte null) - çalışma zamanı kodunda `TryGetComponent` kullan. Ragdoll eklemesi de buna çevrildi.

## Cila 4: rehber, güzergâh şeridi, canlı yolcular, polis sahnesi, ses ve yağmur (2026-10-03, play-mode probe)

- Kaldırıldı: duraklardaki sentez "kalabalık uğultusu" (`AmbientSound`, filtrelenmiş gürültüydü - kullanıcı "beyaz gürültü" dedi) ve mola/ara duraklardaki 60 m'lik ışık sütunu (`Beacon`). Anonslar ve kuşlar duruyor; durağın yerini artık güzergâh şeridi gösteriyor.
- `FirstTripGuide`: ilk seferde solda görev listesi (bavul yerleştir → bilet kontrol → yola çık → ikram ver → varış), ortak durumdan okunuyor (her peer'da, kim yaparsa). Bitince tost + PlayerPrefs `Guide.FirstTripDone`; `FirstTripGuide.Reset()` sıfırlar (menüde düğme yok).
- `RouteStrip`: alt ortada hat şeridi - kalkış, mola (hatta varsa), varış; otobüs işareti kayarak ilerliyor, üstünde sonraki durağa kalan mesafe ("Biniş"/"Molada"); polis çevirmesi varsa kırmızı nokta. Hat uzunlukları `CurrentLine`'dan, istemcide de doğru.
- `PassengerLife` (yolculara çalışma anında): animasyonun üstüne kemik çevirme - oturanlar etrafa bakıyor, kucağında ekranı yanan telefona bakıyor, uyukluyor (gece daha çok), nefes alıyor, otobüsün ivmesiyle savruluyor (kalkışta geri, frende ileri, virajda dışa). Kuyrukta bekleyenler etrafa bakıyor, ağırlık değiştiriyor. Her peer kendi rastgeleliğiyle.
- Kapılar: hareket ederken kayma hızına bağlı motor/ray sesi, kapanırken üç bip (`BusInterior`).
- Motor çalıştırma: marş motoru sesi (0,85 s, sıkıştırma vuruşları + yakalama öksürüğü), motor sesi marştan sonra giriyor; pano arka ışığı (`Gauge_Marks`, `Gauge_Needle`, `Bus_Screen` kopyaları) motorla titreyerek yanıyor, motor durunca sönüyor. İbre testi zaten vardı.
- Yağmur: zemin shader'ında birikintilere damla halkaları (`MuavinRipples`, `_MuavinRain` globali). `BusSpray`: ıslak yolda her tekerleğin arkasından hız ve ıslaklıkla artan su sisi (arka tekerlekler daha çok).
- Polis: `PoliceOfficer` - modelin sabit `Officer`'ı gizlenip yerine canlı memur (sahnedeki `PoliceOfficerTemplate`'ten kopya, lacivert üniforma, şapka, fosforlu yelek - `HumanAppearance.ApplyPolice`). Otobüs yakında durunca ön kapıya yürüyor, baloncukta repliklerini söylüyor; çevirme bitince "İyi yolculuklar!" deyip arabaya dönüyor, otobüs uzaklaşınca kayboluyor.
- Test edilmedi: memurun kapıya yürüyüşü (probe'da sadece doğduğu görüldü), yolcu pozlarının görünüşü, su sisi ve dalgacıkların görüntüsü, seslerin kulağa nasıl geldiği.

## Düzeltme: çay elde hemen dökülüyordu (2026-10-03)

- `BusInterior.RideAcceleration` FixedUpdate'te konumdan iki kez türev alınarak hesaplanıyordu. Otobüs ağdan (NetworkTransform, Update'te) ya da interpolasyonla hareket ederken fizik adımları onu eşit olmayan sıçramalarla görüyor; 1-2 m/s²'lik kalkış yüzlerce m/s² okunuyor, içecek (eşik 1,8 m/s²) anında boşalıyordu.
- Artık Update'te `Vehicle.ForwardSpeed` (her peer'da senkron ve yumuşatılmış) ve dönüş hızından: boyuna (hız değişimi) + yanal (hız × dönüş), 0,2 s zaman sabitiyle yumuşatılmış, ±40 m/s² sınırlı. `RideLongitudinal` / `RideLateral` ayrıca açık; `PassengerLife` savrulması da bunları kullanıyor. Kaza algısı (yolcu, 7,5 m/s²) hâlâ tetikleniyor.
- Probe: 1,6 m/s² kalkışta ivme 1,6 okunuyor, çay %100 kalıyor. Ağdan sürülen otobüste (iki oyunculu) denenmedi.

## Yeni modeller: LED tabela, radar, yol tabelaları, otogar donatıları, yolcu eşyaları, polis kıyafeti (2026-10-03, görüntülü probe)

- Modeller `muavin-sim-assets` klasöründen projeye kopyalandı (Bus_Big, HumanRigged güncellendi; SpeedRadar, RoadSigns, TerminalProps, PassengerProps yeni).
- **glTF X aynası:** glTFast modeli X ekseninde aynalıyor (Blender'da -X olan Unity'de +X). Radar bu yüzden `localScale.x = -1` ile konuyor; `RouteSigns.Write` aynalı ebeveyn altındaki yazıyı geri çeviriyor. Otogar donatıları tarafı `Point_TireShop`'tan okuyor.
- **Otobüs:** `BusDestinationSign` - ön LED "ANKARA - MAMAK", yan LED sırayla güzergâh / "SEFER n" / saat; yazı paneline bir kare sonra sığdırılıyor, panel hafif turuncu parlıyor. Perdeler, koltuk başı örtüleri, fileler, kol dayamaları modelden geliyor (çarpışma yok). `BusExhaust` - `Point_Exhaust`'tan rölantide hafif, gazda koyu duman, marşta kara puf; motor arızalı/yıpranmışsa daha çok. İkisi de `BusExhaust.AddToBuses` ile çalışma anında ekleniyor.
- **Yol tabelaları:** `RouteSigns` (sahnede "RouteSigns") sabit güzergâh boyunca 98 tabela: her km'de kilometre taşı, terminalden çıkışta ve her 10 km'de hız sınırı, her 6 km'de mavi mesafe tabelası (sıradaki 3 hat şehri ve km - uzun adlar küçülüyor), her şehirden 600 m önce yeşil çıkış tabelası. Durak varken alanındakiler gizleniyor.
- **Radar:** `SpeedRadar.glb` (geçici silindirler yalnızca model yoksa). Yakalanınca `RadarFlashClientRpc` ile çift flaş (Light_Flash); geçilince radar 8 s daha duruyor (eskiden anında kayboluyordu).
- **Otogar:** `AddTerminalProps` - kapının yanında peron tabelası (numara 3 + hat), bekleme alanında 4 bank, kanopinin iki ucunda firma yazıhanesi (ışıklı tabela, firma adı).
- **Yolcular:** `PropKit` (sahnede) + `PassengerLife`: telefon modeli (ekranı parlıyor), yeni "okuma" hali (kitap ya da gazete), yolcuların %30'u yürürken/beklerken elinde poşet. Yolculuk dışındaki (havuzdaki) yolcularda eşya gizli.
- **Polis:** `Cap_Police`, `Outfit_PoliceVest`, `Police_Radio` (HumanAppearance varyantlarına eklendi - eklenmeseydi herkeste görünürdü), açık mavi gömlek. Yelek gövdeye çok yakındı (gömlek içinden görünüyordu): mesh normaller boyunca 2 cm şişiriliyor (`HumanAppearance.Inflate`).
- Görsel olarak kontrol edilmedi: telefon/kitap/gazete pozları (oturan yolcu gerekiyor), radar flaşı, gece yazıhane tabelası, egzoz dumanı (motor çalışırken).

## Trafik: daha doğal sürüş, fren/sinyal lambaları, lamba titremesi (2026-10-03, play-mode probe)

- **Sürüş (sunucu, `TrafficManager.Simulate`):** her sürücünün kendi takip süresi (araba 1,1-2,1 s, kamyon 1,8-2,4 s) ve dakikalar içinde ±%3,5 gezinen hızı var. Virajdan önce yavaşlıyor (`CurveSpeed`: önündeki 20-60 m'nin eğriliği, yanal 2,6 m/s², kamyon 2). Kalkış yumuşak ve hızlandıkça azalıyor (kamyon daha ağır); fren boşluğa göre 2-7 m/s².
- **Şerit değiştirme:** önce 1,2-2,4 s sinyal, sonra şerit hâlâ boşsa S eğrisiyle geçiş (yanal 1,4 m/s'ye kadar hızlanıp yavaşlayarak). Ardından 4-8 s bekleme (sinyal - vazgeç - sinyal döngüsü olmasın). Korna verilince hemen kenara çekiyor. Probe: 40 s'de araç başına dakikada 1,5 şerit değişimi, sinyal süresi %3.
- **Lambalar (her peer):** `Car.flags` (fren, sol/sağ sinyal) senkron. Fren lambası yavaşlarken ve dururken gündüz de yanıyor. Sinyaller 0,7 s'de bir yanıp sönüyor; `Car_Indicator` üçgenleri araç uzayında sola/sağa bölünüp ayrı malzeme slotuna konuyor.
- **Gövde:** modeller "Tilt" pivotunun altında: frende burun eğiliyor, kalkışta arka çöküyor, virajda dışa yatıyor (büyük araçlarda 1,5 kat). Şerit değiştirirken burun yeni şeride dönüyor.
- **Lamba titremesi:** far, sinyal ve arka lamba yüzleri trim/boya/kasayla birebir aynı düzlemdeydi (ölçüm: aradaki mesafe 0,0 mm; pikapta arka lamba boyayla, kamyonda kasayla). `LampMesh` model başına bir kopya mesh yapıyor ve lamba yüzlerini normalleri boyunca 8 mm dışarı itiyor (başka parçayla paylaşılan köşeleri değil). Kaynakta düzeltmek için Blender promptu verildi.
- Trafik modelleri güncellendi (Blender'da lambalar dışarı alındı): pikap ve kamyondaki arka lamba çakışması kaynağında gitti. Farlar trime yalnızca arka yüzleriyle değiyor (zararsız). Sinyallerin bazı yüzleri trimle hâlâ aynı düzlemde; koddaki 8 mm dışarı itme bunları kapatıyor, o yüzden kalıyor.

## Cila 5: kayıt kasası, para uçuşu, rapor sayacı, anons, fren izi, mola kalabalığı, gün batımı ve sis (2026-10-03, probe + görüntü)

- **Kayıt (`SaveVault`):** bütün kayıtlar (kariyer, yetenekler, profil, ayarlar, rehber) `SaveVault.Commit` üzerinden: PlayerPrefs + `persistentDataPath/save.json` (geçici dosyaya yazılıp yerine konuyor, önceki `.bak`). Açılışta kayıt defteri boşsa ya da dosyadan eskiyse (`Save.Stamp`) dosyadan geri yükleniyor. Kaydırıcılar 0,5 s gecikmeli, odak kaybında ve çıkışta da yazılıyor. Hassasiyet ve ana ses önceden diske yazılmıyordu. Probe: kayıt defterinden silinen para/XP/isim dosyadan aynen geldi. Not: sefer ortasında çökerse o seferin kazancı yine gider (kariyere sefer sonunda yazılıyor).
- **Para:** `MoneyPop` - bilet kontrolünde ücret, ikramda bahşiş yolcunun başının üstünde "+X TL" (yükselip sönüyor, jeton sesi). İkram artık 25 TL bahşiş veriyor (bardağın doluluğuyla, rapordaki bahşişe ekleniyor). Rapor satır satır yazılıyor, toplam tık sesleriyle sayarak yükseliyor.
- **Anons (N, `CabinAnnouncer` → `TripManager.CabinAnnouncementServerRpc`):** duruma göre metin (biniş/ikram/molaya yaklaşma/molada/varışa yaklaşma/varış, Türkçe yönelme eki `Dative`). PA zili, tost, oturan yolcular başını kaldırıyor, 1-2 yolcu cevap veriyor. Her tür seferde bir kez oturan herkese +4 memnuniyet; 8 s bekleme.
- **Fren (`BusSkid`):** 4,5 m/s² üstü frenleme (ya da hızda el freni) lastik cırlaması ve yolda 90 s'de kaybolan iz (tek dinamik mesh, 900 parça).
- **Mola yeri (`RestStopCrowd`):** sahne kurulumu RestStop prefabına model parçalarından `Point_Table_*` (4) ve `Point_Seat_*` (16 tabure + 3 bankta 6 yer) işaretleri ekliyor. Mola tesisinde oturanların yarısı dolu (önlerinde çay bardağı, `PassengerLife.ForceSeated` ile telefon/gazete/uyuklama), bina köşesinde iki sigara içen (elde sigara, duman), büfede 2-3 kişilik sıra. Polis memuru şablonu kullanılıyor.
- **Gökyüzü (`WorldEnvironment`):** gün doğumu/batımında atmosfer kalınlaşıyor (kızıl gök), sis ve ufuk ışığı turuncu-pembe; alacakaranlıkta mor-lacivert. Sabah sisi (gün doğumundan ~1 saat önce başlayıp 09:30'a kadar): görüş 150 m'ye iniyor, güneş zayıf, gölgeler yumuşak.

## Otobüs filosu ve oyun akışı (2026-10-03, probe)

- **Akış:** Yeni kariyer → 5.000 TL ve "Emektar Midibüs" → otogarda biniş (hat seç) → sefer → rapor → para/XP → seviye ile yeni hatlar ve galeride yeni otobüsler. Yolcu sayısı artık hattın talebi (`Line.demandBase + demandPerLevel × (seviye-1)`, ±%15) ile otobüsün koltukları arasındaki küçük sayı; büyük otobüs uzun hatta daha çok bilet demek. Bavullar otobüsün bölmesine göre sınırlı (bölme başına ~10).
- **`BusCatalog`:** 7 otobüs, kötüden iyiye: Emektar Midibüs (14 koltuk, 165 hp, 88 km/s, 1 bölme, bedava) → Midibüs (19, 240 hp, 15k, sv2) → Klasik Şehirlerarası (24, 300 hp, 40k, sv4) → Şehirlerarası (28, 370 hp, 80k, sv6) → **Lüks 3 Dingil = mevcut Bus_Big** (32, 430 hp, 140k, sv8) → Süper Lüks (38, 480 hp, 220k, sv10) → Amiral Gemisi (44, 540 hp, 340k, sv12, 4 bölme). Konfor ve dayanıklılık da artıyor.
- **Etkileri:** güç (`Vehicle` sürüş kuvveti × hp/430), azami hız sınırı, depo (`BusFuel`), arıza sıklığı (`BusEngine` / dayanıklılık), yolcu sabrı (`Passenger`: sarsıntı/bekleme/susuzluk ÷ konfor), kapasite (`TripManager`), kullanılabilir bagaj bölmeleri (`BaggageCompartment.InService`).
- **`Fleet`:** sahip olunan otobüsler + seferdeki (`Fleet.Owned/Active`, SaveVault'ta). Satın alma (seviye + para), seferde kullanma, %60'a satma. Çok oyunculuda hostun filosu (`Vehicle.netBusModel`, her peer'da uygulanıyor).
- **Galeri:** otogardaki ikinci yazıhane "OTOBÜS GALERİSİ" (`GarageDesk`, E) ve rapordaki "Garaj" butonu → `GarageMenu` (liste, istatistik çubukları, al/kullan/sat). Otobüs yalnızca biniş sırasında (biniş yeniden kurulur) ya da seferler arasında değişir.
- **Modeller:** şimdilik yalnızca Bus_Big var; diğerleri Bus_Big gövdesinde kendi renginde (`BusLook`). 32 koltuktan büyük otobüsler (38, 44) kendi modelleri gelene kadar 32'de kalır. Yolcu havuzu 44'e çıktı. Model şartnamesi: `OTOBUS_MODEL_SARTNAMESI.md`. Bagaj bölmeleri artık modeldeki bütün `BayVolume_*` (harf sırası).
- **Sıradaki iş (modeller gelince):** her model için kurulum hattını ayrı çalıştırıp otobüs başına ağ prefabı üretmek ve seferdeki otobüs değişince gövdeyi değiştirmek. Sahne kurulumu şu an tek "Bus" nesnesine bağlı; prefab başına üretim ve çalışma anında değiştirme gerçek modellerle test edilmeli.
- Probe: midibüsle 14 yolcu/10 bavul; galeride Amiral Gemisi alındı (500k → 160k), biniş yeniden kuruldu; kariyer probe sonunda geri yüklendi.
- **Geliştirici paneli (P):** "Önceki otobüs / Sonraki otobüs" kataloğu döngüyle geziyor (bedava filoya ekleyip hemen seferde kullanıyor, sefer sırasında da; binişteyse biniş yeniden kuruluyor; yalnız host). Altında seferdeki otobüsün satırı. "Kariyeri sıfırla" → "Oyunu sıfırla": iki basışta (3 s içinde) `CareerProgress.NewCareer()` (5.000 TL, seviye 1, yeteneksiz, yalnız emektar midibüs, rehber yeniden) + ana menü; profil adı ve firma kalıyor. Dev kartı 1010 px.
- **Otobüs modelleri (2. deneme):** AI'nın sıfırdan ürettiği modeller kötü çıktı. Yeni yol: `muavin-sim-assets/busses/derive/derive_bus.py` (Blender 5.2, `D:\Steam\steamapps\common\Blender\blender.exe -b`), `Bus_Big_with_signs.blend`'den türetiyor. İşlemler: `T` - ek dingili kemeri ve üstündeki pencere birimiyle çıkarır (y -4,55..-3,20, iki düzlem de direklerin içinde; yakıt kapağı çekici dingilin üstüne), `F` - ön modülü çıkarır (y 0,60..2,275, cam ve bagaj kapağı ortalarından; 1,675 m = cam/kapak aralığı), `I` - aynı modülü çoğaltır. Esneyen parçalar (gövde, cam, zemin, tavan, raflar, perdeler, bagaj kapakları, süsler) bisect + kaydırma + kaynakla; diğerleri kaydırılıyor; bagaj kapakları/perdeler parça gruplarına göre yeniden birleşip sıralanıyor; koltuklar 2+1 olarak yeniden diziliyor ve numaralanıyor. `derive_all.sh` altısını üretir: MidiOld (T,F, aralık 1,05) 10,26 m/19 koltuk/2 bölme, Midi (T,F) 10,26/22/2, CoachOld (T, 1,0) 11,93/25/3, Coach (T) 11,93/28/3, SuperLux (I) 14,95/35/4, Flagship (I,I) 16,63/41/5. Katalog bu sayılara güncellendi. Ön/arka yüzleri hâlâ Bus_Big'inki; stil için AI'ya yalnız ek parça/renk değiştirme promptu verildi.
- **Henüz yapılmadı:** otobüs başına prefab üretimi ve seferdeki otobüsün gövdesini değiştirme (sahne kurulumu tek "Bus"a bağlı). Türetilmiş .glb'ler `derive/` klasöründe, projeye kopyalanmadı.

## Her otobüs kendi gövdesiyle (2026-10-03, probe + görüntü)

- 6 türetilmiş model AI stil geçişinden geçti (`Deco_*` parçalar: ızgara, tampon, şerit, klima, spoiler); karşılaştırma: hiçbir korunan parça silinmemiş/kaymamış. `Assets/Models/busses/`'a kopyalandı.
- **Kurulum:** `BuildBusPrefabs()` her katalog modelini sahne otobüsüyle aynı hattan (`SetupBusModel(path)` → iç mekân, kapılar, bagaj, göstergeler, aynalar, yakıt, radyo...) geçirip `Assets/Prefabs/Buses/<Model>.prefab` kaydediyor; sahne otobüsünün RoadGenerator'ı (güzergâh) `CopySerialized` ile kopyalanıyor, rota modeli çalışma anında adıyla bulunuyor (`Route_AnkaraKirikkale`). Malzemeler model başına (`Assets/Materials/Bus/<Model>/`, Bus_Big varsayılan klasörde), menteşe/silecek ağları model başına (`Generated/<Model>_*.asset`; Bus_Big prefabı `Bus_BigPrefab`). Prefablar `BusNetworkPrefabs.asset` ile NetworkManager'a, `TripManager.busPrefabs`'a (katalog sırası) bağlı. Sahne yine Bus_Big ile başlıyor.
- **Çalışma anı (`TripManager.SwapBus`):** seferdeki otobüsün gövdesi farklıysa (`Vehicle.BodyModel`) sefer başında ya da galeride değişim: şoför bırakılıyor (`Vehicle.ServerForceExit`), içerideki oyuncular `PlayerController.LeaveBusOwnerRpc` ile ön kapının önüne, bavul/yolcu havuza, eski otobüs despawn, prefab aynı yerde spawn, sefer devam. Sonradan doğan otobüse egzoz/LED/iz/su sisi `Vehicle.Awake`'te ekleniyor; `NpcFollower` otobüsü her adımda tazeliyor. Probe: midibüsle başladı, oyuncu içerideyken şehirlerarasına sonra amiral gemisine geçildi; tek otobüs, oyuncu kaldırımda, yol/kapak/takograf bağlı, hata yok.
- Denenmedi: başka bir oyuncu bağlıyken değişim (istemci tarafında sahne otobüsünün yok edilmesi ve yeni otobüsün gelişi NGO'ya bırakıldı), oyun ortasında katılan istemci.
- ~~Bilinen: firma adı camdan ters görünüyor~~ → düzeltildi (aşağıda: `PaintText3D`).

## Otobüs çarpanları, sesler, oyuncu listesi, görüş kırpma ve hata avı (2026-10-03, probe + görüntü)

- **Çarpanlar (`BusCatalog.Spec`):** her otobüste `fuelUse` (`BusFuel` tüketimi ×), `moodPerMinute` (sakin sürüşte oturan yolcunun memnuniyeti dakikada artar, `Passenger`), `fareFactor` (bilet = hat ücreti × çarpan, 10'a yuvarlı, `TripManager`), `tipFactor` (mutlu yolcu ve ikram bahşişi ×), `perk` (galeride tek satır). Son üç otobüs belirgin ayrıştırıldı: Lüks 3 Dingil bilet %115/bahşiş ×1,3/+1,5 keyif; Süper Lüks 520 hp, %135/×1,8/+3, yakıt 0,8; Amiral Gemisi 640 hp, %160/×2,5/+5, dayanıklılık ×3, yakıt 0,7.
- **Ses (`BusCatalog.Voice`):** perde, vuruntu (clatter), gürleme (growl), egzoz, turbo, genel ses, parlaklık (alçak geçiren kesme ×), korna perdesi. `VehicleEngineAudio` ve `BusSignals` uyguluyor. Emektar midibüs tiz ve takırtılı, amiral gemisi kalın ve gürlek, kornası pes.
- **"Viuw viuw":** turbo ıslığının perdesi en çok 1,35'e kadar çıkıyor ve sesi ×0,7 (her gaz açışta siren gibi tarıyordu); fren gıcırtısı (`VehicleBrakeAudio`) 2,9 kHz, salınım 1 Hz/±2 Hz, sesi en çok 0,035. Lastik cırlaması (`BusSkid`) sabit perde, ses ×0,32.
- **Firma yazısı (`Resources/Shaders/PaintText3D`, `UiTheme.PaintTextMaterial`):** tek yüzlü, opak kuyrukta (camdan önce), hafif öne çekik. Görüntüyle doğrulandı: dışarıdan görünüyor, içeriden ve otobüsün içinden karşı taraftan görünmüyor.
- **Galeri:** 11 satır (ad, değer, çubuk): motor, hız, koltuk, konfor, yolcu keyfi, dayanıklılık, depo, yakıt verimi, bilet, bahşiş, bagaj. Çubuk rengi seferdeki otobüse göre: daha iyi yeşil, daha kötü kırmızı. Özellik satırı sarı. Eski "model hazırlanıyor" notu kaldırıldı.
- **Oyuncu isimleri (`PlayerNetInfo`, oyuncu prefabında):** ad (profil adı, sahibi yazar) ve ping (sunucu `NetworkTransport.GetCurrentRtt`, saniyede bir). Diğer oyuncuların başında kameraya dönük, gölgeli, uzaklıkla büyüyen isim (45 m'ye kadar). ESC'de "Oyuncu isimleri: Açık/Kapalı" (kafa sallanmasıyla aynı satır, `Settings.ShowNames`).
- **ESC oyuncu listesi (`PlayerListPanel`):** oyundayken ayarların sağında kart: ad, KURUCU/SEN etiketi, ping (yeşil/sarı/kırmızı). Host için diğerlerinin yanında "Oyundan at" (iki basış, `NetworkManager.DisconnectClient` + sebep). Atılan/bağlantısı kopan istemci ana menüye dönüyor ve sebebi başlıkta görüyor (`MainMenu.WatchConnection`) - önceden ölü dünyada kalıyordu.
- **Görüş kırpma (`RouteCulling`, kendiliğinden kurulur):** rota modeli ve tabelalar (~38 bin renderer) 160 m'lik hücrelere ayrılıyor; yalnızca kameraya sis mesafesi ×1,25 + 60 m (260-1600 m) içindeki hücreler çiziliyor (`Renderer.forceRenderingOff`, başka scriptlerle çakışmıyor), kameranın uzak düzlemi de buna eşit. Probe: 40 bin renderer'ın 34,9 bini kapalı. Unity zaten görüş konisi dışını çizmiyor; bu, uzak hücreleri tamamen eliyor (otobüsün önü ve arkası boyunca yol kalıyor).
- **Bulunan ve düzeltilen hatalar:**
  - İstemci otobüsü sürerken (ya da elinde bavul/bardak varken) oyundan çıkarsa NGO o nesneleri yok ediyordu - otobüs sahneden siliniyordu. Sahnedeki ve otobüs prefablarındaki bütün ağ nesnelerinde `DontDestroyWithOwner`; `Vehicle` ve `PickupInteractable` ayrılan oyuncunun direksiyonunu/elindekini sunucuya geri veriyor.
  - Otobüs değişiminde sahnedeki otobüs `Despawn(true)` ile yok ediliyordu (NGO uyarısı; sonradan katılan istemcide hayalet otobüs riski). Artık `Despawn(false)` + kapatılıyor ("Bus (parked)"). Otobüsü önbelleğe alan 9 yer (trafik, yolcu, bagaj, yakıt pompası, TripManager) kapalı otobüsü bırakıp yenisini buluyor.
  - Trafik, değişimden sonra eski 13 m'lik otobüsün boyunu kullanıyordu; 16,6 m'lik amiral gemisinin ucuna çarpıp onu duraktan 13 m/s ile itiyordu (yolcular "geride kaldı", sinyal cezası). Düzeltildi; şerit aralığında da gerçek boy.
  - Otobüs duraktan ayrılınca terminal/durak modeli kalkıyor; orada kalan oyuncu boşluğa sonsuza dek düşüyordu. `PlayerController.CatchFall`: otobüsün 25 m altına inen ya da 6 s düşen oyuncu ön kapının yanına alınıyor (tost). Geliştirici "Konumu sıfırla" da artık (0,2,0) yerine otobüsün yanına.
  - Ayarlar menüsünde iki butonlu satır boş alanı doldurup devleşiyordu (`CreateButtonRow` esnek yükseklik 0).
  - Motor sesi kaynağı prefab doğarken klipsiz çalmaya çalışıyordu (uyarı); `playOnAwake` kapalı.
  - Eskimiş `RequireOwnership` RPC bayrakları `InvokePermission`'a çevrildi (derleme uyarısı yok).
- **Arayüz:** sol üst durum yazısı (arka plansız, üst çubuğun altına taşıyordu) karta dönüştü: seviye + kasa, XP çubuğu, memnuniyet/yolcu, ikram bekleyen, eldeki.
- Denenmedi: iki gerçek oyuncuyla (isim etiketi görüntüsü, ping, atma) - tek editör örneğinde ikinci istemci açılamıyor. Bilinen risk sürüyor: orijinden 58 km'de float hassasiyeti.
- **Geride kalan duraklar (`TripManager.Retire/TickRetired`):** otogar, mola yeri (kalabalığıyla), market/lastikçi/yakıt/galeri masası, polis noktası ve radar ayrılınca hemen silinmiyor; yerinde kalıyor ve kameranın çizim mesafesinin (`RouteCulling.Range` + 50 m) dışına çıkınca siliniyor (her peer kendi kamerasına göre). Aynı yere yeniden kurulan durak hemen değiştiriliyor. Altındaki binalar, son geride kalan da gidince geri geliyor. Probe: terminal ayrılınca yerinde, 3,5 km uzakta silindi.
- **Kamera çarpışması (`PlayerController.KeepCameraClear`):** üçüncü şahıs (yürürken ve sürüşte takip kamerası) pivottan kameraya küre atışı; ilk engelin önünde duruyor (oyuncunun kendisi, sürülen otobüs ve içindekiler hariç), anında yaklaşıp yavaşça açılıyor; altındaki zeminin en az 30 cm üstünde. Probe: -60° bakışta kamera zemin +0,3 m.
- Park edilen sahne otobüsü: yalnızca ilk değişimde bir kez oluşur (sonraki değişimlerde doğan prefablar `Despawn(true)` ile gerçekten silinir); kapalı nesne Update/çizim/fizik maliyeti taşımaz.
