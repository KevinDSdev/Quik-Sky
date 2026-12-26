using UnityEngine;

namespace PhysicalAtmosphere
{
    /// <summary>
    /// Optional astronomical 24-hour Time-of-Day driver for PhysicalAtmosphereController.
    /// Computes accurate solar elevation & azimuth from Time of Day, Latitude, and Day of Year,
    /// and smoothly rotates the starfield/Milky Way sidereally across the night sky.
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(PhysicalAtmosphereController))]
    [AddComponentMenu("Physical Atmosphere/Physical Atmosphere Time of Day")]
    public class PhysicalAtmosphereTimeOfDay : MonoBehaviour
    {
        [Header("Time of Day")]
        [Tooltip("Local solar time in hours (0 = midnight, 6 = sunrise, 12 = solar noon, 18 = sunset).")]
        [Range(0f, 24f)] public float timeOfDay = 17.5f;

        [Tooltip("Automatically advance Time of Day while in Play Mode.")]
        public bool autoAdvanceInPlayMode = false;

        [Tooltip("Real-time minutes required for one full 24-hour cycle when Auto Advance is enabled.")]
        [Range(0.25f, 120f)] public float dayLengthMinutes = 12f;

        [Header("Geographic Solar Path")]
        [Tooltip("Observer latitude in degrees (+ = Northern Hemisphere, - = Southern Hemisphere).")]
        [Range(-85f, 85f)] public float latitude = 38f;

        [Tooltip("Day of the year (1 = Jan 1, 80 = Spring Equinox, 172 = Summer Solstice, 355 = Winter Solstice).")]
        [Range(1, 365)] public int dayOfYear = 172;

        [Tooltip("World compass offset in degrees (0 = +Z is Geographic North).")]
        [Range(0f, 360f)] public float northHeadingDeg = 0f;

        [Header("Night Sky Sidereal Rotation")]
        [Tooltip("Sync celestial starfield & Milky Way rotation with Time of Day.")]
        public bool syncCelestialRotation = true;

        private PhysicalAtmosphereController m_Controller;

        private void OnEnable()
        {
            m_Controller = GetComponent<PhysicalAtmosphereController>();
            ApplySolarPosition();
        }

        private void OnValidate()
        {
            if (m_Controller == null)
                m_Controller = GetComponent<PhysicalAtmosphereController>();
            ApplySolarPosition();
        }

        private void Update()
        {
            if (Application.isPlaying && autoAdvanceInPlayMode && dayLengthMinutes > 0.01f)
            {
                float hoursPerSecond = 24f / (dayLengthMinutes * 60f);
                timeOfDay = Mathf.Repeat(timeOfDay + Time.deltaTime * hoursPerSecond, 24f);
            }

            ApplySolarPosition();
        }

        public void ApplySolarPosition()
        {
            if (m_Controller == null)
                m_Controller = GetComponent<PhysicalAtmosphereController>();
            if (m_Controller == null)
                return;

            ComputeSolarAngles(timeOfDay, latitude, dayOfYear, northHeadingDeg, out float elevationDeg, out float azimuthDeg);

            m_Controller.sunControlMode = SunControlMode.ElevationAndAzimuth;
            m_Controller.sunElevation = elevationDeg;
            m_Controller.sunAzimuth = azimuthDeg;

            if (syncCelestialRotation && m_Controller.profile != null)
            {
                // 360 degrees per 24 hours + seasonal offset
                float siderealDeg = Mathf.Repeat((timeOfDay / 24f) * 360f + (dayOfYear / 365f) * 360f, 360f);
                m_Controller.profile.celestialRotation = siderealDeg;
            }
        }

        /// <summary>
        /// Computes astronomical solar elevation and azimuth (degrees clockwise from North)
        /// using standard solar declination and hour-angle spherical astronomy.
        /// </summary>
        public static void ComputeSolarAngles(
            float solarTimeHours,
            float latitudeDeg,
            int dayOfYear,
            float northHeadingDeg,
            out float elevationDeg,
            out float azimuthDeg)
        {
            // Solar declination angle (radians)
            float declinationRad = 23.44f * Mathf.Deg2Rad * Mathf.Sin(2f * Mathf.PI * (284f + dayOfYear) / 365f);
            float latRad = Mathf.Clamp(latitudeDeg, -89f, 89f) * Mathf.Deg2Rad;

            // Hour angle: 0 at solar noon (12:00), -90° at 06:00, +90° at 18:00
            float hourAngleRad = (solarTimeHours - 12f) * 15f * Mathf.Deg2Rad;

            float sinLat = Mathf.Sin(latRad);
            float cosLat = Mathf.Cos(latRad);
            float sinDec = Mathf.Sin(declinationRad);
            float cosDec = Mathf.Cos(declinationRad);
            float cosH = Mathf.Cos(hourAngleRad);
            float sinH = Mathf.Sin(hourAngleRad);

            // Solar altitude (elevation)
            float sinElev = Mathf.Clamp(sinLat * sinDec + cosLat * cosDec * cosH, -1f, 1f);
            float elevRad = Mathf.Asin(sinElev);
            elevationDeg = elevRad * Mathf.Rad2Deg;

            // Solar azimuth (clockwise from geographic North: 0=N, 90=E, 180=S, 270=W)
            float y = -cosDec * sinH;
            float x = sinDec * cosLat - cosDec * sinLat * cosH;
            float azRad = Mathf.Atan2(y, x);
            azimuthDeg = Mathf.Repeat(azRad * Mathf.Rad2Deg + northHeadingDeg, 360f);
        }

        public string GetFormattedTime()
        {
            int hours = Mathf.FloorToInt(Mathf.Repeat(timeOfDay, 24f));
            int mins = Mathf.FloorToInt((timeOfDay - Mathf.Floor(timeOfDay)) * 60f);
            return $"{hours:00}:{mins:00}";
        }
    }
}
