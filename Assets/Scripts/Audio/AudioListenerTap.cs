using UnityEngine;

// Put on the game's listeners by AudioDevices: on the listener, OnAudioFilterRead gets the game's
// whole finished mix, which goes to the output device picked in the settings.
public class AudioListenerTap : MonoBehaviour
{
    private void OnAudioFilterRead(float[] data, int channels) => AudioDevices.OnMix(data, channels);
}
