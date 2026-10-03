# Otobüs modeli şartnamesi (Muavin Sim)

> **Yeni otobüs eklemenin yolu:** sıfırdan modelleme yerine `muavin-sim-assets/busses/derive/derive_bus.py` ile `Bus_Big_with_signs.blend`'den türet (ek dingili çıkar `T`, ön modülü çıkar `F` / ekle `I`, koltuk aralığı, renkler), sonra yalnızca `Deco_*` parçalarla stil ver (gövdeye dokunmadan), `Assets/Models/busses/`'a kopyala, `BusCatalog`'a satır ekle, sahne kurulumunu çalıştır (`BuildBusPrefabs` prefabını üretir). Aşağıdaki kurallar türetilmiş modellerde zaten sağlanıyor.

Bütün otobüs modelleri `Assets/Models/busses/Bus_Big.glb` ile **aynı parça adlarını, eksenleri ve kuralları** kullanır; oyunun kodu (sahne kurulumu, sürüş, kapılar, bagaj, koltuklar, ışıklar, göstergeler) parçaları adlarıyla bulur. Yeni bir otobüs = bu şartnameye uyan bir `.glb` + `Assets/Scripts/Career/BusCatalog.cs`'te bir satır.

## Eksenler ve ölçek
- Birim metre, gerçek ölçek. Bütün transformlar uygulanmış, modifier'lar uygulanmış.
- Kök nesne: `Bus_<Ad>` (ör. `Bus_Midi`). Aşağıdaki bütün parçalar bu kökün **doğrudan çocuğu**.
- Orijin: aracın tam ortasının altında, zeminde (tekerleklerin altı = 0).
- Blender'da: aracın **önü +Y**, **sağ tarafı (kapı tarafı) +X**, yukarı +Z. (glTF'te ön -Z, sağ +X olur.)
- Dışa aktarma: glTF 2.0 (.glb), +Y Up açık, Apply Modifiers açık, kamera/ışık/animasyon yok → `Assets/Models/busses/Bus_<Ad>.glb`.

## Zorunlu parçalar (adlar birebir)
**Gövde**
- `Bus_Body` — dış kabuk (malzemeler: `Bus_Paint` boyalı yüzey, `Bus_BlackGloss` siyah bantlar, `Bus_InteriorTrim` iç kaplama).
- `Bus_Glass_Windows` — bütün yan/ön/arka camlar (`Bus_Glass`).
- `WheelWells` — çamurluk içleri.
- `Plates`, `Logo_Front`, `Logo_Rear`, `Trim_*` (krom süsler) — isteğe bağlı.

**İç mekân**
- `Int_Floors` — yürünen bütün zeminler tek nesnede: yolcu tabanı, koridor, kapı basamakları (her basamak yatay bir yüz; basamak yüksekliği ≤ 0,22 m), şoför bölümü (`Bus_Floor`).
- `Int_Ceiling` — tavan; ortasında boydan boya tavan LED şeridi (`Bus_CeilingLight`).
- `Int_Dashboard` — gösterge paneli (katı parça), `Int_Partitions` — şoför arkası/kapı yanı bölmeler (katı parçalar).
- `Int_AisleCarpet` (`Bus_Carpet`), `Int_OverheadRacks` (bagaj rafları), `Int_LuggageBays` (bagaj bölmesi iç duvarları, `Bus_BayFloor`).
- `Int_Galley` — orta kapının hemen arkasında, kapı tarafında ikram tezgâhı (çay/su dolabı; `Bus_Galley`, `Bus_Dash`, `Bus_MetalDark`). ~1 × 0,8 m, tezgâh üstü ~0,95 m (yolcu tabanından).

**Koltuklar**
- Yolcu koltukları blok blok: tekli `Seat_07`, ikili `Seat_02-03`, arka sıra boydan boya `Seat_28-32_RearBench`. Numaralar 01'den başlar, önden arkaya artar; bir blok içinde **aracın solundan sağına** (ikilide küçük numara koridor tarafında).
- Her koltukta oturak üstü düz ve yatay olmalı (kodu oturma noktası oturağın üstünü bulur), arkalık arkada.
- Koridor: iki taraftaki bloklar arasında en az 0,45 m boşluk.
- İsteğe bağlı detaylar aynı numarayla: `SeatCover_Head_NN` (`Bus_HeadrestCover`), `Seat_Net_NN` (`Bus_SeatNet`), `Seat_Armrest_NN`.
- `Seat_Driver` + `Seat_Driver_Pedestal`, `Steering_Column`, `Steering_Wheel` (kendi merkezinde dönebilir pivot), `Point_DriverEye` (şoförün göz hizası, öne bakan Empty).
- `Seat_Muavin` (yola bakan katlanır koltuk) + `Platform_Muavin` (kapı tarafı duvara yaslı küçük platform) + `Point_MuavinSeat` (oturağın 5 cm üstü). **Ön kapıdan koridora geçişi kapatmamalı: kapı → koridor yolu boyunca en az 0,7 m serbest genişlik.**

**Kapılar** (ikisi de sağ tarafta)
- `Door_Front` (+ çocuğu `Door_Front_Glass`) — şoförün sağında ön kapı.
- `Door_Middle` (+ çocuğu `Door_Middle_Glass`) — yolcu kapısı, aracın ortasına yakın; arkasında basamaklı merdiven boşluğu.
- `Trigger_FrontDoor`, `Trigger_MiddleDoor` — her kapının dışında, zeminde Empty.
- `Rail_Front_1`, `Rail_Front_2`, `Rail_Middle_1`, `Rail_Middle_2`, `Rail_Middle_Stair` — kapı tutamakları (`Bus_Chrome`).

**Bagaj**
- Tabanın altında bölmeler: `BayVolume_A`, `BayVolume_B`, … (önden arkaya harf sırası) — her biri **Küp gösterimli Empty**, ölçeği bölmenin yarı boyutu (kutu -1..1 arası). Orta kapının merdiven boşluğuyla çakışmasın.
- Her bölmenin iki yanında kapak: sol `BayDoor_L1, L2…`, sağ `BayDoor_R1, R2…` (numara = bölme sırası). Kapaklar üstten menteşeli; pivot üst kenarda.

**Motor** (arkada)
- `Engine_Bay` (bölme duvarları), `EngineHatch` (arka kapak, pivot üst kenarda), içinde `Engine_Block`, `Engine_Belts`, `Engine_CoolantTank`, `Engine_Drive`, `Engine_Exhaust`, `Engine_Fan`, `Engine_FuelFilter`, `Engine_Hoses`, `Engine_Intake`, `Engine_OilCap`, `Engine_Radiator`, `Engine_Turbo`, `Engine_ValveCovers` (malzemeler `Engine_*`).
- `Exhaust_Pipe` + `Point_Exhaust` (boru ağzında, dumanın çıktığı yöne bakan Empty).

**Tekerlekler** (her biri kendi merkezinde pivotlu, `Bus_Rubber`, `Bus_Rim`)
- `Wheel_Front_L`, `Wheel_Front_R` (dönen ön aks), `Wheel_Drive_L`, `Wheel_Drive_R` (çekici aks).
- 3 dingilli otobüslerde ayrıca `Wheel_Tag_L`, `Wheel_Tag_R` (arka ek dingil).

**Işıklar ve sinyaller**
- `Lights_Head` (`Bus_HeadLens`), `Lights_DRL`, `Lights_Tail` (`Bus_TailLight`), `Lights_Brake` (`Bus_BrakeLight`), `Lights_Reverse` (`Bus_ReverseLens`), `Lights_SideMarkers` (`Bus_Amber`).
- Sinyaller: `Blinker_FL`, `Blinker_FR`, `Blinker_RL`, `Blinker_RR`, `Blinker_SL`, `Blinker_SR` (`Bus_Blinker`).
- **Hiçbir lamba yüzü gövdeyle aynı düzlemde olmasın: gövdeden en az 5 mm dışarıda.**

**Kokpit**
- `Gauge_Cluster` ve ibreler `Gauge_Needle_Speed`, `Gauge_Needle_Rpm`, `Gauge_Needle_Boost`, `Gauge_Needle_Fuel` (her ibre kendi dönme merkezinde pivotlu, dinlenirken tam yukarı bakar); malzemeler `Gauge_Face`, `Gauge_Marks`, `Gauge_Needle`, `Gauge_Housing`, `Gauge_Chrome`, `Gauge_Red`, `Gauge_Green`.
- Uyarı lambaları: `Lamp_Handbrake`, `Lamp_HighBeam`, `Lamp_LowFuel`, `Lamp_Retarder`, `Lamp_Turn_L`, `Lamp_Turn_R` (`Lamp_Red/Blue/Amber/Green`).
- `Wiper_L`, `Wiper_R` (pivot dip noktada).

**Aynalar, yakıt, tabelalar, perdeler**
- `Mirror_Arm_L/R`, `Mirror_Head_L/R`, `Mirror_Glass_L/R` (`Bus_MirrorGlass`).
- `FuelFlap`, `FuelCap`, `Point_FuelInlet` (sağ yanda - kapı tarafı - arka tekerleklerin hemen önünde, ~1 m yükseklikte; dışarı bakan Empty).
- LED hat tabelası: `Sign_DestinationFront` + `Sign_DestinationFront_Face` (`Bus_DestinationLED`) + `Point_DestinationFront`; yan: `Sign_DestinationSide` + `Sign_DestinationSide_Face` + `Point_DestinationSide`.
- `Curtain_L01…`, `Curtain_R01…` (`Bus_Curtain`) — isteğe bağlı.

## Malzeme adları
`Bus_Paint, Bus_BlackGloss, Bus_InteriorTrim, Bus_Glass, Bus_Floor, Bus_Carpet, Bus_CeilingLight, Bus_BayFloor, Bus_Galley, Bus_Dash, Bus_MetalDark, Bus_Chrome, Bus_Rim, Bus_Rubber, Bus_HeadLens, Bus_TailLight, Bus_BrakeLight, Bus_ReverseLens, Bus_Amber, Bus_Blinker, Bus_MirrorGlass, Bus_Plate, Bus_Screen, Bus_SeatCover, Bus_SeatLeather, Bus_SeatNet, Bus_HeadrestCover, Bus_Curtain, Bus_DestinationLED, Door_Seal, Engine_*, Gauge_*, Lamp_*`. Hiçbir mesh malzemesiz kalmasın (oyunda pembe görünür).
