<template>
  <Label text="yuri is yes" class="yuri-btn" />
</template>

<style scoped>
.yuri-btn {
  position: relative;
  display: inline-flex;
  align-items: center;
  justify-content: center;
  padding: 12px 28px;
  border: none;
  border-radius: 999px;
  font-size: 15px;
  font-weight: 600;
  letter-spacing: 1px;
  color: #fff;
  background: linear-gradient(135deg, #ff6ec4 0%, #7873f5 100%);
  cursor: pointer;
  overflow: hidden;
  box-shadow: 0 6px 20px rgba(120, 115, 245, 0.35);
  transition:
      transform 0.25s cubic-bezier(0.34, 1.56, 0.64, 1),
      box-shadow 0.25s ease,
      filter 0.25s ease;
  animation: yuri-float 3s ease-in-out infinite;
}

/* 持续轻微呼吸浮动 */
@keyframes yuri-float {
  0%, 100% {
    transform: translateY(0);
  }
  50% {
    transform: translateY(-3px);
  }
}

/* 悬浮：上浮 + 光晕增强 */
.yuri-btn:hover {
  transform: translateY(-6px) scale(1.03);
  box-shadow:
      0 12px 28px rgba(120, 115, 245, 0.45),
      0 0 24px rgba(255, 110, 196, 0.35);
  filter: brightness(1.08);
  animation-play-state: paused;
}

/* 点击：按压回弹 */
.yuri-btn:active {
  transform: translateY(-2px) scale(0.97);
  box-shadow: 0 4px 12px rgba(120, 115, 245, 0.35);
  transition-duration: 0.08s;
}

/* 扫光效果：一条斜向高光从左到右掠过 */
.yuri-btn::before {
  content: "";
  position: absolute;
  top: 0;
  left: -120%;
  width: 60%;
  height: 100%;
  background: linear-gradient(
      120deg,
      transparent 0%,
      rgba(255, 255, 255, 0.45) 50%,
      transparent 100%
  );
  transform: skewX(-20deg);
  transition: left 0.6s ease;
  pointer-events: none;
}

.yuri-btn:hover::before {
  left: 130%;
}

/* 底部光晕：悬浮时向外扩散 */
.yuri-btn::after {
  content: "";
  position: absolute;
  inset: 0;
  border-radius: inherit;
  box-shadow: 0 0 0 0 rgba(255, 110, 196, 0.5);
  transition: box-shadow 0.4s ease;
  pointer-events: none;
}

.yuri-btn:hover::after {
  box-shadow: 0 0 0 10px rgba(255, 110, 196, 0);
}

/* 尊重用户"减少动态效果"偏好 */
@media (prefers-reduced-motion: reduce) {
  .yuri-btn,
  .yuri-btn::before,
  .yuri-btn::after {
    animation: none;
    transition: none;
  }
}
</style>