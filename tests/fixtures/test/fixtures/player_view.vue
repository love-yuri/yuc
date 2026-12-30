<script setup lang="ts">
const props = defineProps<{ title: string; playing: boolean }>();
const emit = defineEmits<{ toggle: [] }>();
</script>

<template>
  <VBox class="gap-2">
    <Label class="title">{{ title }}</Label>
    <Button @click="emit('toggle')">{{ playing ? '暂停' : '播放' }}</Button>
  </VBox>
</template>

<style scoped>
.title {
  font-size: 16px;
  color: #172033;
}
</style>

<preview lang="json">
{
  "width": 320,
  "height": 180,
  "props": {
    "title": "Song",
    "playing": false
  }
}
</preview>
