+"""Download the two local models once. The app itself never needs the network."""
+import hashlib
+import shutil
+import sys
+import time
+import urllib.request
+from concurrent.futures import ThreadPoolExecutor, as_completed
+from pathlib import Path
+
+MODELS = Path(__file__).resolve().parent / 'models'
+WHISPER = MODELS / 'whisper-small.en'
+QWEN = MODELS / 'qwen2.5-1.5b-instruct-q4_k_m.gguf'
+FILES = [
+    ('Systran/faster-whisper-small.en', 'master', 'config.json', 2657, '666a9605530ac1f61fa8177f3702b4dacec9966749e42610839fcc32661d5fae'),
+    ('Systran/faster-whisper-small.en', 'master', 'tokenizer.json', 2128466, '929c5252409436dce1b38a75d1abbcb5e132d170d8e324e4e04ed915fa2d22df'),
+    ('Systran/faster-whisper-small.en', 'master', 'vocabulary.txt', 422309, 'ff77588746d3a2595d32ab5b69ffd7b95ce2441ac57533cb66fc3eb575a115cf'),
+    ('Systran/faster-whisper-small.en', 'master', 'model.bin', 483545366, '62b2a45b05ee59acb4a5341b33ee35e041395d378d418a18acfe4c9e768ee37a'),
+    ('Qwen/Qwen2.5-1.5B-Instruct-GGUF', 'e8b19c78f775ccbcf6df15ceace6bb5276f09765', 'qwen2.5-1.5b-instruct-q4_k_m.gguf', 1117320736, '6a1a2eb6d15622bf3c96857206351ba97e1af16c30d7a74ee38970e434e9407e'),
+]
+
+
+def digest(path):
+    with path.open('rb') as f:
+        return hashlib.file_digest(f, 'sha256').hexdigest()
+
+
+def download_chunk(url, start, end):
+    for attempt in range(7):
+        try:
+            req = urllib.request.Request(url, headers={'Range': f'bytes={start}-{end}', 'User-Agent': 'Mozilla/5.0'})
+            with urllib.request.urlopen(req, timeout=90) as response:
+                data = response.read()
+            if len(data) == end - start + 1:
+                return data
+        except Exception:
+            pass
+        time.sleep(min(8, 1 + attempt))
+    raise RuntimeError(f'Download failed for {url} bytes {start}-{end}. Check your connection and run setup again.')
+
+
+def download(repo, rev, name, target, size, sha):
+    target.parent.mkdir(parents=True, exist_ok=True)
+    if target.exists() and target.stat().st_size == size and digest(target) == sha:
+        print(f'{target.name}: already verified', flush=True)
+        return
+    part = target.with_suffix(target.suffix + '.part')
+    done = part.stat().st_size if part.exists() else 0
+    if done > size or done < 0:
+        part.unlink(missing_ok=True)
+        done = 0
+    url = f'https://www.modelscope.cn/models/{repo}/resolve/{rev}/{name}'
+    step = 8 * 1024 * 1024
+    ranges = [(start, min(size, start + step) - 1) for start in range(done, size, step)]
+    print(f'{target.name}: {done / 1e6:.0f}/{size / 1e6:.0f} MB already here, downloading {len(ranges)} chunks', flush=True)
+    if ranges:
+        with part.open('ab') as out, ThreadPoolExecutor(max_workers=8) as pool:
+            jobs = {pool.submit(download_chunk, url, a, b): (a, b) for a, b in ranges}
+            finished = 0
+            for job in as_completed(jobs):
+                out.write(job.result())
+                finished += 1
+                if finished % 5 == 0 or finished == len(jobs):
+                    print(f'{target.name}: {finished}/{len(jobs)} chunks', flush=True)
+            out.flush()
+    if part.stat().st_size != size:
+        part.unlink(missing_ok=True)
+        raise RuntimeError(f'{target.name} was incomplete. Run setup again to resume.')
+    if digest(part) != sha:
+        part.unlink(missing_ok=True)
+        raise RuntimeError(f'{target.name} failed checksum verification. Run setup again.')
+    part.replace(target)
+    print(f'{target.name}: ready', flush=True)
+
+
+if __name__ == '__main__':
+    for repo, rev, name, size, sha in FILES:
+        target = WHISPER / name if 'faster-whisper' in repo else QWEN
+        download(repo, rev, name, target, size, sha)
+    print('All models are ready.')
*** End Patch