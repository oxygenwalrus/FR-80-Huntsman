# Solstice 0.8.1

A stealthy 1-megaton nuclear bomb for the FR-80 Huntsman. Since Huntsman 0.5.34 it is part of the aircraft's DLL; before that it was a separate add-on (`HuntsmanEvent.dll`). An old add-on file left in `BepInEx/plugins` is ignored and can be deleted.

**To use it:** turn on event content in the mission settings and look in Whole Bay for Solstice (1 Mt). Without event content it is not offered.

- One per aircraft. Price 95 million (the game's 250 kt bomb: 28), charged and refunded like any weapon.
- Each bomb takes one warhead from the airbase's nuclear stockpile, like the game's own nuclear bombs. It is not offered when the stockpile is empty or before the mission allows strategic weapons. An unused bomb goes back.
- Radar signature 0.0008 (250 kt bomb: 0.2), so a radar sees the falling bomb at about a quarter of the distance. Visible from 1,500 m instead of 4,000 m.
- Mass 1,100 kg with the fin area scaled alike, so it falls, glides and steers like the 250 kt bomb.
- Arms 16 seconds after release and detonates below 500 m (1650 ft). The blast reaches about 13 km: release from high altitude and turn away.

Not tested online. All its settings are those of the game's own nuclear bombs apart from the figures above.

For developers: `model.py` writes the shape (numpy), `paint.py` the three paint sheets (numpy, scipy, Pillow, Windows fonts), `icon.py` the loadout icon. Start the game with `-solsticeCheck` to log a check of registration, event filtering, stats, model, cloud and stock isolation.
