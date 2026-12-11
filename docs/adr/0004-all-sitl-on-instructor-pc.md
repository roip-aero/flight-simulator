# All SITL instances run on the instructor PC

**Superseded by [0006](0006-host-and-sitl-in-docker-on-instructor-pc.md)** (SITL now runs in the Docker stack; this ADR is otherwise unchanged in spirit).

Every GCS's SITL runs next to the host on the instructor PC (`-I` instance offsets), so GCS PCs run only the IG and QGroundControl and need no launcher agent. SITL is light enough for this at 3 classes × 3 GCS. The instructor PC becomes a single point of failure, which is acceptable for a demo.
