const motion = matchMedia('(prefers-reduced-motion: reduce)');
const controls = document.querySelector('#carousel-controls');

for (const carousel of document.querySelectorAll('.showcase')) {
  carousel.append(controls.content.cloneNode(true));
  const slides = carousel.querySelector('.slides');
  const frames = [...slides.querySelectorAll('figure')];
  const toggle = carousel.querySelector('.toggle');
  const count = carousel.querySelector('.count');
  let playing = !motion.matches;
  let visible = false;
  let current = 0;
  let timer;

  function update() {
    clearTimeout(timer);
    count.textContent = `${current + 1} / ${frames.length}`;
    toggle.setAttribute('aria-label', playing ? 'Pause slideshow' : 'Play slideshow');
    toggle.classList.toggle('paused', !playing);
    slides.setAttribute('aria-live', playing ? 'off' : 'polite');

    const video = frames[current].querySelector('video');
    if (!playing || !visible || document.hidden) {
      video?.pause();
    } else if (video && !video.error) {
      video.play().catch(error => {
        if (error.name === 'NotAllowedError') pause();
      });
    } else {
      timer = setTimeout(() => step(1), 6500);
    }
  }

  function pause() {
    playing = false;
    update();
  }

  function step(direction) {
    const video = frames[current].querySelector('video');
    if (video) {
      video.pause();
      if (video.readyState) video.currentTime = 0;
    }
    frames[current].hidden = true;
    current = (current + direction + frames.length) % frames.length;
    frames[current].hidden = false;
    update();
  }

  for (const video of slides.querySelectorAll('video')) {
    video.addEventListener('ended', () => step(1));
    video.addEventListener('error', update);
  }
  toggle.addEventListener('click', () => {
    playing = !playing;
    update();
  });
  carousel.querySelector('.previous').addEventListener('click', () => step(-1));
  carousel.querySelector('.next').addEventListener('click', () => step(1));
  slides.addEventListener('focusin', pause);
  carousel.addEventListener('keydown', event => {
    if (event.key === 'ArrowLeft' || event.key === 'ArrowRight') {
      event.preventDefault();
      step(event.key === 'ArrowLeft' ? -1 : 1);
    }
  });
  motion.addEventListener('change', () => { if (motion.matches) pause(); });
  document.addEventListener('visibilitychange', update);
  new IntersectionObserver(([entry]) => {
    visible = entry.intersectionRatio >= 0.35;
    update();
  }, { threshold: 0.35 }).observe(carousel);
  update();
}
