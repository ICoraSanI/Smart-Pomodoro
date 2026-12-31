"""Generate original notification effects and looping ambience with Python 3."""
import math
import random
import wave
from array import array
from pathlib import Path

rate = 22050
random.seed(210)

def write(name, samples):
    path = Path(__file__).with_name(name + ".wav")
    with wave.open(str(path), "wb") as file:
        file.setparams((1, 2, rate, 0, "NONE", ""))
        file.writeframes(array("h", (round(30000 * max(-1, min(1, x))) for x in samples)).tobytes())

def tone(name, pitch, length, repeats=1, decay=5):
    def sample(t):
        result = 0
        for i in range(repeats):
            age = t - i * .24
            if age >= 0:
                phase = math.tau * pitch * age
                result += (math.sin(phase) + .27 * math.sin(phase * 2.01)) * min(1, age * 160) * math.exp(-decay * age)
        return .44 * result * min(1, (length-t)*45)
    write(name, (sample(i/rate) for i in range(round(length*rate))))

tone("Classic bell", 880, 1.4)
tone("Digital", 1046, .24, decay=22)
tone("Piano", 392, 1.2)
tone("Click", 700, .07, decay=95)
tone("Double bell", 660, 1.35, 2)
tone("Celebration", 784, 1.7, 3)
tone("Soft alert", 523, .75, decay=7)
tone("Deep bell", 294, 1.7, decay=4)

def ambient(name):
    low = high = crackle = 0
    birds = [(random.uniform(1, 18), random.uniform(1400, 3200)) for _ in range(10)]
    for i in range(rate*20):
        t = i/rate
        noise = random.uniform(-1, 1)
        low += .015*(noise-low)
        high += .2*(noise-high)
        if name == "Fireplace":
            if random.random() < .001:
                crackle = random.random()*.8
            crackle *= .977
            sound = 1.7*low + .24*high + noise*crackle
        elif name == "Forest":
            sound = .42*high + low
            for start, frequency in birds:
                age = t-start
                if 0 < age < .21:
                    sound += .16*math.sin(math.tau*(frequency+450*age)*age)*math.sin(math.pi*age/.21)
        else:
            sound = .9*low + .17*high
            for f in (143, 191, 224, 317, 406, 560):
                sound += .026*math.sin(t*f*math.tau + 2*math.sin(t*f*.021))*math.sin(t*f*.009)
            if random.random() < .00004:
                crackle = .16
            crackle *= .9993
            sound += crackle*math.sin(t*math.tau*2040)
        yield sound*min(1, t*30, (20-t)*30)

for name in ("Fireplace", "Forest", "Coffee shop"):
    write(name, ambient(name))
