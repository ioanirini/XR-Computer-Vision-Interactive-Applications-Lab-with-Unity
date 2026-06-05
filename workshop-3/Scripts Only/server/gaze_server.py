import cv2
import time
import threading
import platform
import numpy as np
import mediapipe as mp

from fastapi import FastAPI
from fastapi.middleware.cors import CORSMiddleware
import uvicorn

# ============================================================
# RAW GAZE SERVER FOR UNITY-ONLY CALIBRATION
# ------------------------------------------------------------
# This server does NOT do screen calibration.
# It only sends stable raw eye/head features to Unity as gaze_x/gaze_y.
# Unity should do the final calibration inside the Game view.
# Endpoint stays: http://127.0.0.1:8000/gaze
# ============================================================

CAMERA_INDEX = 0
USE_DSHOW_ON_WINDOWS = True
MIRROR_CAMERA = True

UNITY_SCREEN_WIDTH = 1920
UNITY_SCREEN_HEIGHT = 1080

SHOW_CAMERA_WINDOW = True
WINDOW_NAME = "Raw Gaze Server - Unity Calibration Only"
AUTO_MINIMIZE_PREVIEW_AFTER_SECONDS = 3.0  # set 0 to never auto-minimize

# Raw signal weights. These do NOT need to be perfect because Unity calibrates.
# Eye gives direction detail. Head gives larger movement and helps vertical.
EYE_WEIGHT_X = 0.70
HEAD_WEIGHT_X = 0.30
EYE_WEIGHT_Y = 0.35
HEAD_WEIGHT_Y = 0.65

# Smoothing. Higher = faster, lower = smoother.
SMOOTHING = 0.28

# Ignore tiny jitter in virtual pixels.
DEADZONE_PIXELS = 4.0

# If a frame jumps too much, reject it to avoid sudden spikes.
MAX_JUMP_PIXELS = 420.0

PRINT_DEBUG_EVERY_SECONDS = 1.0

latest_gaze = {
    "looking": False,
    "gaze_x": UNITY_SCREEN_WIDTH / 2,
    "gaze_y": UNITY_SCREEN_HEIGHT / 2,
    "confidence": 0.0,
    "timestamp": time.time(),
    "debug": "starting raw Unity-only server",
    "calibrated": False,
}

lock = threading.Lock()

mp_face_mesh = mp.solutions.face_mesh
face_mesh = mp_face_mesh.FaceMesh(
    static_image_mode=False,
    max_num_faces=1,
    refine_landmarks=True,
    min_detection_confidence=0.5,
    min_tracking_confidence=0.5,
)


def clamp(v, lo, hi):
    return max(lo, min(hi, v))


def normalized_to_pixel(landmark, width, height):
    return np.array([landmark.x * width, landmark.y * height], dtype=np.float32)


def eye_ratio(landmarks, iris_ids, corner_ids, top_id, bottom_id, frame_width, frame_height):
    iris_points = [normalized_to_pixel(landmarks[i], frame_width, frame_height) for i in iris_ids]
    iris_center = np.mean(iris_points, axis=0)

    corner_points = [normalized_to_pixel(landmarks[i], frame_width, frame_height) for i in corner_ids]
    xs = [p[0] for p in corner_points]
    left_x = min(xs)
    right_x = max(xs)

    top = normalized_to_pixel(landmarks[top_id], frame_width, frame_height)
    bottom = normalized_to_pixel(landmarks[bottom_id], frame_width, frame_height)
    top_y = min(top[1], bottom[1])
    bottom_y = max(top[1], bottom[1])

    eye_w = max(1.0, right_x - left_x)
    eye_h = max(1.0, bottom_y - top_y)

    rx = (iris_center[0] - left_x) / eye_w
    ry = (iris_center[1] - top_y) / eye_h

    return clamp(rx, 0.0, 1.0), clamp(ry, 0.0, 1.0), iris_center


def estimate_raw_gaze(face_landmarks, frame_width, frame_height):
    landmarks = face_landmarks.landmark

    LEFT_EYE_CORNERS = [33, 133]
    RIGHT_EYE_CORNERS = [362, 263]
    LEFT_EYE_TOP = 159
    LEFT_EYE_BOTTOM = 145
    RIGHT_EYE_TOP = 386
    RIGHT_EYE_BOTTOM = 374
    LEFT_IRIS = [468, 469, 470, 471]
    RIGHT_IRIS = [473, 474, 475, 476]

    left_rx, left_ry, left_iris_center = eye_ratio(
        landmarks, LEFT_IRIS, LEFT_EYE_CORNERS, LEFT_EYE_TOP, LEFT_EYE_BOTTOM, frame_width, frame_height
    )
    right_rx, right_ry, right_iris_center = eye_ratio(
        landmarks, RIGHT_IRIS, RIGHT_EYE_CORNERS, RIGHT_EYE_TOP, RIGHT_EYE_BOTTOM, frame_width, frame_height
    )

    eye_x = (left_rx + right_rx) / 2.0
    eye_y = (left_ry + right_ry) / 2.0

    xs = [lm.x for lm in landmarks]
    ys = [lm.y for lm in landmarks]
    face_center_x = (min(xs) + max(xs)) / 2.0
    face_center_y = (min(ys) + max(ys)) / 2.0

    nose = landmarks[1]
    head_x = 0.65 * face_center_x + 0.35 * nose.x
    head_y = 0.65 * face_center_y + 0.35 * nose.y

    # Combined raw feature. It is intentionally not calibrated to screen.
    combined_x = EYE_WEIGHT_X * eye_x + HEAD_WEIGHT_X * head_x
    combined_y = EYE_WEIGHT_Y * eye_y + HEAD_WEIGHT_Y * head_y

    raw_x = clamp(combined_x, 0.0, 1.0) * UNITY_SCREEN_WIDTH
    # Unity screen Y is bottom-up; camera/face Y is top-down.
    raw_y = (1.0 - clamp(combined_y, 0.0, 1.0)) * UNITY_SCREEN_HEIGHT

    face_w = max(xs) - min(xs)
    confidence = clamp((face_w - 0.08) / 0.18, 0.0, 1.0)

    debug = (
        f"raw=({raw_x:.0f},{raw_y:.0f}) "
        f"eye=({eye_x:.3f},{eye_y:.3f}) "
        f"head=({head_x:.3f},{head_y:.3f}) "
        f"conf={confidence:.2f}"
    )

    return True, raw_x, raw_y, confidence, debug, left_iris_center, right_iris_center


def try_minimize_window():
    if AUTO_MINIMIZE_PREVIEW_AFTER_SECONDS <= 0:
        return
    if platform.system().lower() != "windows":
        return
    try:
        import ctypes
        hwnd = ctypes.windll.user32.FindWindowW(None, WINDOW_NAME)
        if hwnd:
            ctypes.windll.user32.ShowWindow(hwnd, 6)  # SW_MINIMIZE
    except Exception:
        pass


def webcam_loop():
    global latest_gaze

    if USE_DSHOW_ON_WINDOWS and platform.system().lower() == "windows":
        cap = cv2.VideoCapture(CAMERA_INDEX, cv2.CAP_DSHOW)
    else:
        cap = cv2.VideoCapture(CAMERA_INDEX)

    cap.set(cv2.CAP_PROP_FRAME_WIDTH, 1280)
    cap.set(cv2.CAP_PROP_FRAME_HEIGHT, 720)
    cap.set(cv2.CAP_PROP_FPS, 30)

    if not cap.isOpened():
        print("ERROR: Could not open webcam. Try CAMERA_INDEX = 1 or 2.")
        return

    smoothed_x = UNITY_SCREEN_WIDTH / 2
    smoothed_y = UNITY_SCREEN_HEIGHT / 2
    previous_x = smoothed_x
    previous_y = smoothed_y
    last_print = 0.0
    start_time = time.time()
    minimized = False

    print("Raw Unity-only gaze server started.")
    print("Do final calibration inside Unity. Press ESC in this camera window only when you want to stop the server.")

    while True:
        success, frame = cap.read()
        if not success or frame is None:
            continue

        if MIRROR_CAMERA:
            frame = cv2.flip(frame, 1)

        frame_height, frame_width, _ = frame.shape
        rgb = cv2.cvtColor(frame, cv2.COLOR_BGR2RGB)
        results = face_mesh.process(rgb)

        looking = False
        gaze_x = smoothed_x
        gaze_y = smoothed_y
        confidence = 0.0
        debug = "no face"
        left_iris_center = None
        right_iris_center = None

        if results.multi_face_landmarks:
            face_landmarks = results.multi_face_landmarks[0]
            looking, raw_x, raw_y, confidence, debug, left_iris_center, right_iris_center = estimate_raw_gaze(
                face_landmarks, frame_width, frame_height
            )

            if looking:
                jump = np.linalg.norm(np.array([raw_x - previous_x, raw_y - previous_y]))

                if jump < MAX_JUMP_PIXELS:
                    dx = raw_x - smoothed_x
                    dy = raw_y - smoothed_y
                    dist = np.linalg.norm(np.array([dx, dy]))

                    if dist > DEADZONE_PIXELS:
                        smoothed_x = smoothed_x + dx * SMOOTHING
                        smoothed_y = smoothed_y + dy * SMOOTHING

                    previous_x = raw_x
                    previous_y = raw_y
                else:
                    debug += " | rejected jump"

                gaze_x = smoothed_x
                gaze_y = smoothed_y

        with lock:
            latest_gaze = {
                "looking": bool(looking),
                "gaze_x": float(gaze_x),
                "gaze_y": float(gaze_y),
                "confidence": float(confidence),
                "timestamp": time.time(),
                "debug": debug,
                "calibrated": False,
            }

        now = time.time()
        if now - last_print > PRINT_DEBUG_EVERY_SECONDS:
            print(latest_gaze)
            last_print = now

        if SHOW_CAMERA_WINDOW:
            if looking:
                px = int((gaze_x / UNITY_SCREEN_WIDTH) * frame_width)
                py = int((1.0 - gaze_y / UNITY_SCREEN_HEIGHT) * frame_height)
                cv2.circle(frame, (px, py), 12, (0, 255, 0), -1)
                if left_iris_center is not None and right_iris_center is not None:
                    cv2.circle(frame, tuple(left_iris_center.astype(int)), 3, (255, 255, 0), -1)
                    cv2.circle(frame, tuple(right_iris_center.astype(int)), 3, (255, 255, 0), -1)
                cv2.putText(frame, "RAW GAZE - CALIBRATE IN UNITY", (20, 40), cv2.FONT_HERSHEY_SIMPLEX, 0.8, (0, 255, 0), 2)
            else:
                cv2.putText(frame, "NO FACE", (20, 40), cv2.FONT_HERSHEY_SIMPLEX, 1, (0, 0, 255), 2)

            cv2.putText(frame, "Leave this running. Unity does calibration.", (20, frame_height - 25), cv2.FONT_HERSHEY_SIMPLEX, 0.65, (255, 255, 255), 2)
            cv2.imshow(WINDOW_NAME, frame)

            if not minimized and AUTO_MINIMIZE_PREVIEW_AFTER_SECONDS > 0 and now - start_time > AUTO_MINIMIZE_PREVIEW_AFTER_SECONDS:
                try_minimize_window()
                minimized = True

            if cv2.waitKey(1) & 0xFF == 27:
                break

    cap.release()
    cv2.destroyAllWindows()


app = FastAPI()
app.add_middleware(
    CORSMiddleware,
    allow_origins=["*"],
    allow_credentials=True,
    allow_methods=["*"],
    allow_headers=["*"],
)


@app.get("/")
def root():
    return {"status": "running", "mode": "raw_unity_calibration_only", "endpoint": "/gaze"}


@app.get("/gaze")
def get_gaze():
    with lock:
        return latest_gaze


if __name__ == "__main__":
    thread = threading.Thread(target=webcam_loop, daemon=True)
    thread.start()
    uvicorn.run(app, host="127.0.0.1", port=8000)
